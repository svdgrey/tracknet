using Npgsql;

namespace TrackNet.Gps;

public sealed partial class PostgresGpsStore
{
    public async Task<GpsDevice?> Resolve(GpsIdentity identity, CancellationToken ct)
    {
        ValidateIdentity(identity);
        await using var connection = await source.OpenConnectionAsync(ct);
        return await Resolve(connection, null, identity, ct);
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

        var ids = new List<int>();
        await using (var existing = Command(connection, transaction, """
            SELECT id, imei
            FROM public.module
            WHERE (@serial <> '' AND @name <> ''
                AND manufacturer = @manufacturer AND device_name = @name AND serial_no = @serial)
                OR (@imei <> '' AND imei = @imei)
            FOR UPDATE
            """,
            ("manufacturer", details.Manufacturer), ("name", details.DeviceName ?? ""),
            ("serial", serial ?? ""), ("imei", imei ?? "")))
        await using (var reader = await existing.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                if (imei != null && !reader.IsDBNull(1)
                    && reader.GetString(1).Length > 0 && reader.GetString(1) != imei)
                {
                    return null;
                }
                ids.Add(reader.GetInt32(0));
            }
        }

        // Never merge conflicting IMEI and manufacturer/model/serial records.
        if (ids.Count > 1)
        {
            return null;
        }
        if (ids.Count == 0)
        {
            await using var insert = Command(connection, transaction, """
                INSERT INTO public.module (
                    serial_no, imei, state, accept_data, manufacturer, device_name, version
                ) VALUES (
                    NULLIF(@serial, ''), NULLIF(@imei, ''), false, true,
                    @manufacturer, NULLIF(@name, ''), NULLIF(@version, '')
                )
                """,
                ("serial", serial ?? ""), ("imei", imei ?? ""),
                ("manufacturer", details.Manufacturer), ("name", details.DeviceName ?? ""),
                ("version", details.FirmwareVersion ?? ""));
            await insert.ExecuteNonQueryAsync(ct);
        }
        else
        {
            await using var allowed = Command(connection, transaction, """
                SELECT COALESCE((to_jsonb(m)->>'accept_data')::boolean, true)
                FROM public.module m WHERE id = @id
                """, ("id", ids[0]));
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
                ("imei", imei ?? ""), ("id", ids[0]));
            await identify.ExecuteNonQueryAsync(ct);
        }

        var device = await Resolve(connection, transaction, identity, ct);
        if (device is null)
        {
            // Disposal rolls back passport changes for disabled/ambiguous assignments.
            return null;
        }
        await UpdateDeviceDetails(connection, transaction, device.ModuleId, details, ct);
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
                    THEN COALESCE(device_name, NULLIF(@name, ''))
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
        GpsIdentity identity, CancellationToken ct)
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
            LEFT JOIN public.vehicle v ON v.module_id = m.id
            WHERE m.{column} = @key
                AND (@manufacturer = '' OR to_jsonb(m)->>'manufacturer' = @manufacturer)
                AND (@deviceName = '' OR to_jsonb(m)->>'device_name' = @deviceName)
                AND COALESCE((to_jsonb(m)->>'accept_data')::boolean, true)
                AND NOT EXISTS (
                    SELECT 1 FROM public.mobile other
                    WHERE other.module_id = m.id AND other.tableoid <> 'public.vehicle'::regclass
                )
            ORDER BY m.id, v.id
            LIMIT 2
            """, ("key", identity.Value), ("manufacturer", manufacturer), ("deviceName", deviceName));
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
