using Npgsql;

namespace TrackNet.Gps;

public sealed partial class PostgresGpsStore
{
    public async Task<GpsDevice?> Resolve(GpsIdentity identity, CancellationToken ct)
    {
        ValidateIdentity(identity);
        await using var connection = await source.OpenConnectionAsync(ct);
        return await Resolve(connection, null, identity, ct, registrationScope);
    }

    public async Task<GpsDevice?> Register(GpsIdentity identity, GpsDeviceDetails details, CancellationToken ct)
    {
        ValidateIdentity(identity);
        ValidateDeviceDetails(details);
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);

        var serial = details.SerialNumber ?? (identity.Kind == IdentityKind.SerialNumber ? identity.Value : null);
        var imei = details.Imei ?? (identity.Kind == IdentityKind.Imei ? identity.Value : null);
        ValidateRegistrationIdentity(identity, details, serial, imei);

        // Serialize registration across both identity keys, including a later IMEI update.
        await using (var gate = Command(connection, transaction, "SELECT pg_advisory_xact_lock(174829, 1)"))
        {
            await gate.ExecuteNonQueryAsync(ct);
        }

        var matches = new List<(int Id, int Priority)>();
        await using (var existing = Command(connection, transaction, """
            SELECT id, CASE
                WHEN @serial <> '' AND @name <> '' AND manufacturer = @manufacturer
                    AND (device_name = @name OR (@previousName <> '' AND device_name = @previousName))
                    AND serial_no = @serial THEN 1
                WHEN @imei <> '' AND imei = @imei THEN 2
                ELSE 3 END AS priority
            FROM public.module
            WHERE (@serial <> '' AND @name <> ''
                AND manufacturer = @manufacturer
                AND (device_name = @name OR (@previousName <> '' AND device_name = @previousName))
                AND serial_no = @serial)
                OR (@imei <> '' AND imei = @imei)
                OR (@serial <> '' AND serial_no = @serial
                    AND NULLIF(btrim(manufacturer), '') IS NULL
                    AND NULLIF(btrim(device_name), '') IS NULL
                    AND NULLIF(btrim(imei), '') IS NULL)
            FOR UPDATE
            """,
            ("manufacturer", details.Manufacturer), ("name", details.DeviceName ?? ""),
            ("previousName", details.PreviousDeviceName ?? ""),
            ("serial", serial ?? ""), ("imei", imei ?? "")))
        await using (var reader = await existing.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                matches.Add((reader.GetInt32(0), reader.GetInt32(1)));
            }
        }

        // Prefer the complete passport, then IMEI, then a unique unqualified legacy serial.
        var priority = matches.Count == 0 ? 0 : matches.Min(match => match.Priority);
        var candidates = matches.Where(match => match.Priority == priority).ToArray();
        // An IMEI already owned by another row is a conflict, not permission to merge rows.
        if (candidates.Length > 1 || (priority == 1 && matches.Any(match => match.Priority == 2)))
        {
            return null;
        }
        int moduleId;
        if (candidates.Length == 0)
        {
            await using var insert = Command(connection, transaction, """
                INSERT INTO public.module (
                    serial_no, imei, state, accept_data, manufacturer, device_name, version
                ) VALUES (
                    NULLIF(@serial, ''), NULLIF(@imei, ''), false, true,
                    @manufacturer, NULLIF(@name, ''), NULLIF(@version, '')
                )
                RETURNING id
                """,
                ("serial", serial ?? ""), ("imei", imei ?? ""),
                ("manufacturer", details.Manufacturer), ("name", details.DeviceName ?? ""),
                ("version", details.FirmwareVersion ?? ""));
            moduleId = (int)(await insert.ExecuteScalarAsync(ct))!;
        }
        else
        {
            moduleId = candidates[0].Id;
            await using var allowed = Command(connection, transaction, """
                SELECT COALESCE((to_jsonb(m)->>'accept_data')::boolean, true)
                FROM public.module m WHERE id = @id
                """, ("id", moduleId));
            if (!Equals(await allowed.ExecuteScalarAsync(ct), true))
            {
                return null;
            }
            await using var identify = Command(connection, transaction, """
                UPDATE public.module
                SET manufacturer = @manufacturer,
                    serial_no = COALESCE(NULLIF(@serial, ''), serial_no),
                    imei = COALESCE(NULLIF(@imei, ''), imei)
                WHERE id = @id
                """,
                ("manufacturer", details.Manufacturer), ("serial", serial ?? ""),
                ("imei", imei ?? ""), ("id", moduleId));
            await identify.ExecuteNonQueryAsync(ct);
        }

        // Complete an adopted legacy passport before resolving its qualified serial identity.
        await UpdateDeviceDetails(connection, transaction, moduleId, details, ct);
        var device = await Resolve(connection, transaction, identity, ct, registrationScope);
        if (device is null || device.ModuleId != moduleId)
        {
            // Disposal rolls back passport changes for disabled/ambiguous assignments.
            return null;
        }
        await transaction.CommitAsync(ct);
        return device;
    }

    private static async Task UpdateDeviceDetails(
        NpgsqlConnection connection, NpgsqlTransaction transaction,
        int moduleId, GpsDeviceDetails details, CancellationToken ct)
    {
        await using var update = Command(connection, transaction, """
            UPDATE public.module
            SET manufacturer = @manufacturer,
                device_name = CASE WHEN @preserveName
                    THEN COALESCE(NULLIF(btrim(device_name), ''), NULLIF(@name, ''))
                    ELSE COALESCE(NULLIF(@name, ''), device_name)
                END,
                version = COALESCE(NULLIF(@version, ''), version)
            WHERE id = @id
            """,
            ("id", moduleId), ("manufacturer", details.Manufacturer),
            ("name", details.DeviceName ?? ""), ("version", details.FirmwareVersion ?? ""),
            ("preserveName", details.PreserveKnownDeviceName));
        await update.ExecuteNonQueryAsync(ct);
    }

    private static async Task<GpsDevice?> Resolve(
        NpgsqlConnection connection, NpgsqlTransaction? transaction,
        GpsIdentity identity, CancellationToken ct,
        DeviceRegistrationScope scope = DeviceRegistrationScope.Vehicles)
    {
        var column = identity.Kind switch
        {
            IdentityKind.Imei => "imei",
            IdentityKind.SerialNumber => "serial_no",
            _ => throw new InvalidDataException("Unknown identity kind.")
        };
        var manufacturer = identity.Kind == IdentityKind.SerialNumber ? identity.Manufacturer ?? "" : "";
        var deviceName = identity.Kind == IdentityKind.SerialNumber ? identity.DeviceName ?? "" : "";
        await using var command = Command(connection, transaction, $"""
            SELECT m.id, v.id
            FROM public.module m
            LEFT JOIN public.vehicle v ON v.module_id = m.id AND NOT @moduleOnly
            WHERE m.{column} = @key
                AND (@manufacturer = '' OR to_jsonb(m)->>'manufacturer' = @manufacturer)
                AND (@deviceName = '' OR to_jsonb(m)->>'device_name' = @deviceName)
                AND COALESCE((to_jsonb(m)->>'accept_data')::boolean, true)
                AND (@moduleOnly OR NOT EXISTS (
                    SELECT 1 FROM public.mobile other
                    WHERE other.module_id = m.id AND other.tableoid <> 'public.vehicle'::regclass
                ))
            ORDER BY m.id, v.id
            LIMIT 2
            """, ("key", identity.Value), ("manufacturer", manufacturer), ("deviceName", deviceName),
            ("moduleOnly", scope == DeviceRegistrationScope.AllModules));
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }
        var device = new GpsDevice(identity, reader.GetInt32(0), reader.IsDBNull(1) ? null : reader.GetInt32(1));
        return await reader.ReadAsync(ct) ? null : device;
    }

    private static NpgsqlCommand Command(
        NpgsqlConnection connection, NpgsqlTransaction? transaction,
        string sql, params (string Name, object Value)[] arguments)
    {
        var command = new NpgsqlCommand(sql, connection, transaction) { CommandTimeout = 30 };
        foreach (var (name, value) in arguments)
        {
            command.Parameters.AddWithValue(name, value);
        }
        return command;
    }
}
