using System.Text.Json;
using Npgsql;
using TrackNet.Gps.Messaging;
using TrackNet.Gps.Tracing;
using Vitex.Messages;

namespace TrackNet.Gps;

public sealed partial class PostgresGpsStore(
    NpgsqlDataSource source,
    TimeZoneInfo legacyZone,
    bool createPartitions = true,
    string? messagingProtocol = null,
    DeviceRegistrationScope registrationScope = DeviceRegistrationScope.Vehicles,
    GpsQualityOptions? qualityOptions = null,
    TimeProvider? timeProvider = null) : IGpsStore
{
    private readonly GpsQualityPolicy qualityPolicy = new(qualityOptions);
    private readonly GpsQualityOptions qualitySettings = qualityOptions ?? new();
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;

    public Task Save(GpsDevice device, GpsRecord[] records, CancellationToken ct) =>
        SaveWithCount(device, records, ct);

    public async Task<int> SaveWithCount(GpsDevice device, GpsRecord[] records, CancellationToken ct, GpsReception? reception = null)
    {
        if (registrationScope != DeviceRegistrationScope.Vehicles)
            throw new InvalidOperationException("Module-only registration cannot write GPS positions.");
        ValidateIdentity(device.Identity);
        if (records.Length is < 1 or > 255)
        {
            throw new InvalidDataException("Invalid batch size.");
        }
        var receivedAt = clock.GetUtcNow();
        var accepted = records.Where(record => !qualityPolicy.ShouldDiscard(record, receivedAt))
            .Select(record => qualityPolicy.Evaluate(record, receivedAt)).ToArray();
        foreach (var record in accepted)
        {
            Validate(record);
        }

        await using var connection = await source.OpenConnectionAsync(ct);
        // DDL commits before inherited-table reads, avoiding read-to-schema lock upgrades.
        var positions = accepted.Where(p => p.Quality?.CoordinatesValid != false).ToArray();
        if (createPartitions && device.VehicleId.HasValue && positions.Length > 0)
        {
            await VerifyAssignment(connection, null, device, ct);
            await PrepareMonthTables(connection, positions, ct);
        }

        await using var transaction = await connection.BeginTransactionAsync(ct);
        await LockDeviceAndVehicle(connection, transaction, device, ct);
        await VerifyAssignment(connection, transaction, device, ct);
        if (!device.VehicleId.HasValue)
        {
            // Detached devices are acknowledged without writing positions or IO.
            await transaction.CommitAsync(ct);
            return 0;
        }

        var savedQuality = new List<(DateTimeOffset Time, GpsQuality Quality)>();
        var vehicle = device.VehicleId.Value;
        var screening = qualitySettings.AntiSpoofEnabled && positions.Length > 0
            ? await BeginScreening(connection, transaction, vehicle, ct) : null;
        var rejected = 0;
        var resumed = 0;
        GpsRecord? latestFix = null;
        string[] rejection = accepted.Length == 0 ? ["future-time"] : [];
        var nextServerTime = receivedAt;
        foreach (var point in accepted.OrderBy(p => p.Time))
        {
            var record = point;
            if (record.Quality != null)
            {
                record = record with { Time = await AvailableServerTime(connection, transaction, device.VehicleId.Value, nextServerTime, ct) };
                nextServerTime = record.Time.AddTicks(10);
            }
            if (screening != null && record.Quality?.CoordinatesValid != false)
            {
                var time = ToPositionTime(record.Time, preserveSubsecond: record.Quality != null);
                var fix = new TrackFix(time, record.Latitude, record.Longitude, record.Speed!.Value);
                var result = await Screen(connection, transaction, vehicle, screening, fix, record, ct);
                if (result is FixDecision.Jump or FixDecision.Impossible or FixDecision.Recovering)
                {
                    rejection = ["anti-spoof"];
                    rejected++;
                    continue;
                }
                if (result == FixDecision.Resume)
                {
                    resumed++;
                    record = record with { DistanceMeters = 0 };
                }
            }
            record = await SavePosition(connection, transaction, vehicle, record, ct);
            if (record.Quality is { CoordinatesValid: false } invalid)
                rejection = invalid.Reasons;
            else
            {
                latestFix = record;
                rejection = [];
            }
            if (messagingProtocol != null)
            {
                var packet = GpsMessages.CreatePacket(messagingProtocol, device, record);
                await PostgresDeviceMessageStore.InsertIncoming(connection, transaction, packet,
                    MessageProtocol.Serialize(packet, incoming: true), ct);
            }
            if (record.Quality != null) savedQuality.Add((record.Time, record.Quality));
        }
        if (rejected > 0 && screening?.Live.Active == true)
        {
            // Keep the last known location and its time, but don't show stale motion.
            await using var clear = Command(connection, transaction,
                "UPDATE public.vehicle SET speed=NULL WHERE id=@id AND speed IS NOT NULL", ("id", vehicle));
            await clear.ExecuteNonQueryAsync(ct);
        }
        await UpdateModuleTimestamp(connection, transaction, device.ModuleId, ct);
        await transaction.CommitAsync(ct);
        reception?.Observe(receivedAt, latestFix, rejection,
            (accepted.Length == 0 ? records : accepted).Max(p => p.Quality?.DeviceTime ?? p.Time), legacyZone);
        if (screening != null)
        {
            if (screening.Live.Active) activeFilters[vehicle] = screening.Live;
            else activeFilters.TryRemove(vehicle, out _);
        }
        if (rejected + resumed > 0)
            DeviceTraceContext.Message("GPS антиспуфінг", new { vehicle, rejected, resumed });
        if (accepted.Length != records.Length)
            DeviceTraceContext.Message("GPS відхилено: час пристрою випереджає сервер",
                new { receivedAt, discarded = records.Length - accepted.Length });
        foreach (var (time, quality) in savedQuality)
            DeviceTraceContext.Message(quality.CoordinatesValid
                ? "Час GPS скориговано до часу приймання сервером"
                : "Телеметрію збережено: GPS недостовірний, використано час сервера", new { time, quality });
        return positions.Length - rejected;
    }

    private static async Task VerifyAssignment(
        NpgsqlConnection connection, NpgsqlTransaction? transaction,
        GpsDevice device, CancellationToken ct)
    {
        if (await Resolve(connection, transaction, device.Identity, ct) != device)
        {
            throw new InvalidDataException("Device assignment changed or is ambiguous.");
        }
    }

    private static async Task LockDeviceAndVehicle(
        NpgsqlConnection connection, NpgsqlTransaction transaction,
        GpsDevice device, CancellationToken ct)
    {
        // Keep this order: collectors and API reassignment share these row locks.
        await using var moduleLock = Command(connection, transaction,
            "SELECT id FROM public.module WHERE id = @id FOR UPDATE", ("id", device.ModuleId));
        await moduleLock.ExecuteNonQueryAsync(ct);
        if (device.VehicleId.HasValue)
        {
            await using var vehicleLock = Command(connection, transaction,
                "SELECT id FROM public.vehicle WHERE id = @id FOR UPDATE", ("id", device.VehicleId.Value));
            await vehicleLock.ExecuteNonQueryAsync(ct);
        }
    }

    private async Task<GpsRecord> SavePosition(
        NpgsqlConnection connection, NpgsqlTransaction transaction,
        int vehicleId, GpsRecord record, CancellationToken ct)
    {
        var time = ToPositionTime(record.Time, preserveSubsecond: record.Quality != null);
        // Check IO even for repeated GPS points. Any conflict rolls back the whole packet.
        if (record.Telemetry != null || record.Quality != null)
        {
            var telemetry = record.Telemetry ?? new GpsTelemetry(messagingProtocol ?? "gps", 0, 0, 0, []);
            await SaveTelemetry(connection, transaction, vehicleId, time, telemetry, record.Quality, ct);
        }
        // IO and inbox events survive a bad fix, but it must not break a track or
        // advance the last fix past an archived point that arrives out of order.
        if (record.Quality is { CoordinatesValid: false })
        {
            await using var clear = Command(connection, transaction, """
                UPDATE public.vehicle SET speed = NULL
                WHERE id = @id AND speed IS NOT NULL AND (latest_pos_time IS NULL OR latest_pos_time < @time)
                """, ("id", vehicleId), ("time", time));
            await clear.ExecuteNonQueryAsync(ct);
            await RestoreLastKnownPosition(connection, transaction, vehicleId, ct);
            return record;
        }
        if (await FindDuplicatePosition(connection, transaction, vehicleId, time, record, ct) is { } duplicate)
        {
            return duplicate;
        }

        var distance = await GetDistance(connection, transaction, vehicleId, time, record, ct);
        await EnsurePartition(connection, transaction, time, ct);
        await InsertPosition(connection, transaction, vehicleId, time, record, distance, ct);
        await UpdateLatestPosition(connection, transaction, vehicleId, time, record, ct);
        return record;
    }

    private DateTime ToPositionTime(DateTimeOffset timestamp, bool preserveSubsecond = false)
    {
        var localTime = TimeZoneInfo.ConvertTime(timestamp, legacyZone).DateTime;
        var precision = preserveSubsecond ? 10 : TimeSpan.TicksPerSecond; // PostgreSQL microseconds.
        return new DateTime(localTime.Ticks - localTime.Ticks % precision, DateTimeKind.Unspecified);
    }

    private async Task<DateTimeOffset> AvailableServerTime(NpgsqlConnection connection, NpgsqlTransaction transaction,
        int vehicleId, DateTimeOffset receivedAt, CancellationToken ct)
    {
        // Several peripheral events in one batch may have the same broken GPS time.
        // Keep every event; do not collapse them into one legacy whole-second row.
        var result = receivedAt.AddTicks(-(receivedAt.Ticks % 10));
        // Leave whole-second timestamps available for valid legacy GPS packets.
        if (result.Ticks % TimeSpan.TicksPerSecond == 0) result = result.AddTicks(10);
        while (true)
        {
            await using var command = Command(connection, transaction,
                """
                SELECT EXISTS(SELECT 1 FROM public.position WHERE mobile_id=@vehicle AND time=@time)
                    OR EXISTS(SELECT 1 FROM public.tracknet_gps_io WHERE mobile_id=@vehicle AND time=@time)
                """,
                ("vehicle", vehicleId), ("time", ToPositionTime(result, preserveSubsecond: true)));
            if (await command.ExecuteScalarAsync(ct) is false) return result;
            result = result.AddTicks(10);
        }
    }

    private static async Task<GpsRecord?> FindDuplicatePosition(
        NpgsqlConnection connection, NpgsqlTransaction transaction,
        int vehicleId, DateTime time, GpsRecord record, CancellationToken ct)
    {
        await using var command = Command(connection, transaction, """
            SELECT latitude, longitude, speed, direction, sattelits, distance
            FROM public.position
            WHERE mobile_id = @vehicle AND time = @time
            LIMIT 2
            """, ("vehicle", vehicleId), ("time", time));
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }
        // A1 reports an absolute odometer, checked in SaveTelemetry. A retry can
        // arrive in a new session without the previous reading used for the delta.
        // Reuse the committed delta for both comparison and message identity.
        if (record.Telemetry?.Source == "itrack-a1" && !reader.IsDBNull(5))
            record = record with { DistanceMeters = reader.GetInt32(5) };
        // Distinct UTC instants may share a legacy timestamp at DST fallback.
        // Never silently overwrite either a conflict or multiple stored rows.
        if (!MatchesPosition(reader, record) || await reader.ReadAsync(ct))
        {
            throw new InvalidDataException("Conflicting GPS timestamp.");
        }
        return record;
    }

    private static bool MatchesPosition(NpgsqlDataReader reader, GpsRecord record)
    {
        bool samePosition;
        if (record.Satellites == 0)
        {
            samePosition = reader.IsDBNull(0) && reader.IsDBNull(1) && reader.IsDBNull(2);
        }
        else
        {
            var sameSpeed = record.Speed == null
                ? reader.IsDBNull(2)
                : !reader.IsDBNull(2) && reader.GetInt32(2) == record.Speed;
            samePosition = !reader.IsDBNull(0) && !reader.IsDBNull(1)
                && reader.GetDecimal(0) == record.Latitude
                && reader.GetDecimal(1) == record.Longitude
                && sameSpeed;
        }
        samePosition &= !reader.IsDBNull(3) && reader.GetInt32(3) == record.Direction
            && !reader.IsDBNull(4) && reader.GetInt32(4) == record.Satellites;
        if (record.DistanceMeters.HasValue && record.Satellites > 0 && record.Speed.HasValue)
        {
            samePosition &= reader.GetInt32(5) == record.DistanceMeters.Value;
        }
        return samePosition;
    }

    private async Task<int> GetDistance(
        NpgsqlConnection connection, NpgsqlTransaction transaction,
        int vehicleId, DateTime time, GpsRecord record, CancellationToken ct)
    {
        var hasFixAndSpeed = record.Satellites > 0 && record.Speed.HasValue;
        var distance = hasFixAndSpeed ? record.DistanceMeters ?? 0 : 0;
        await using var command = Command(connection, transaction, """
            SELECT latest_pos_time, latitude, longitude, speed
            FROM public.vehicle
            WHERE id = @vehicle
            """, ("vehicle", vehicleId));
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct) || reader.IsDBNull(0)
            || reader.IsDBNull(1) || reader.IsDBNull(2) || reader.IsDBNull(3) || !hasFixAndSpeed)
        {
            return distance;
        }
        var previousTime = reader.GetDateTime(0);
        if (qualitySettings.TrackGap.Connects(previousTime, time))
        {
            distance = record.DistanceMeters ?? Distance(
                reader.GetDecimal(1), reader.GetDecimal(2), record.Latitude, record.Longitude);
        }
        return distance;
    }

    private static async Task InsertPosition(
        NpgsqlConnection connection, NpgsqlTransaction transaction,
        int vehicleId, DateTime time, GpsRecord record, int distance, CancellationToken ct)
    {
        var table = MonthTableName(time);
        var state = record.LegacyInputs?.State
            ?? (record.Speed > 5 && record.Satellites > 0 ? 8192 : 0);
        await using var command = Command(connection, transaction, $"""
            INSERT INTO public.{table} (
                time, mobile_id, state, latitude, longitude, speed,
                direction, sattelits, distance, digital_im, digital_is,
                digital_os, analog_is1, analog_is2, analog_is3
            ) VALUES (
                @time, @vehicle, @state,
                @lat, @lon, @speed,
                @direction, @sat, @distance, @mask, @inputs, @outputs,
                @analog1, @analog2, @analog3
            )
            """,
            ("time", time),
            ("vehicle", vehicleId),
            ("state", state),
            ("lat", record.Latitude),
            ("lon", record.Longitude),
            ("speed", record.Speed ?? -1),
            ("direction", record.Direction),
            ("sat", record.Satellites),
            ("distance", distance),
            ("mask", (int)(record.LegacyInputs?.Mask ?? 0)),
            ("inputs", (int)(record.LegacyInputs?.Inputs ?? 0)),
            ("outputs", (int)(record.LegacyInputs?.Outputs ?? 0)),
            ("analog1", (int)(record.LegacyInputs?.Analog1 ?? 0)),
            ("analog2", (int)(record.LegacyInputs?.Analog2 ?? 0)),
            ("analog3", (int)(record.LegacyInputs?.Analog3 ?? 0)));
        await command.ExecuteNonQueryAsync(ct);
    }

    private async Task UpdateLatestPosition(
        NpgsqlConnection connection, NpgsqlTransaction transaction,
        int vehicleId, DateTime time, GpsRecord record, CancellationToken ct)
    {
        await using var command = Command(connection, transaction, """
            UPDATE public.vehicle
            SET latitude = @lat,
                longitude = @lon,
                speed = @speed,
                -- Course over ground is unreliable at rest. Match the trip movement threshold.
                direction = CASE WHEN @speed > 4 THEN @direction ELSE direction END,
                latest_pos_time = @time
            WHERE id = @id AND (latest_pos_time IS NULL OR latest_pos_time < @time)
            """,
            ("id", vehicleId),
            ("time", time),
            ("lat", record.Latitude),
            ("lon", record.Longitude),
            ("speed", record.Speed ?? -1),
            ("direction", record.Direction));
        await command.ExecuteNonQueryAsync(ct);
    }

    private async Task UpdateModuleTimestamp(
        NpgsqlConnection connection, NpgsqlTransaction transaction,
        int moduleId, CancellationToken ct)
    {
        var now = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, legacyZone).DateTime;
        await using var command = Command(connection, transaction, """
            UPDATE public.module SET update_time = @now WHERE id = @id
            """, ("id", moduleId), ("now", DateTime.SpecifyKind(now, DateTimeKind.Unspecified)));
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task SaveTelemetry(
        NpgsqlConnection connection, NpgsqlTransaction transaction,
        int vehicleId, DateTime time, GpsTelemetry telemetry, GpsQuality? quality, CancellationToken ct)
    {
        // Canonical order/casing makes repeats independent of IO grouping on the wire.
        var content = new Dictionary<string, object?>
        {
            ["EventId"] = telemetry.EventId,
            ["Priority"] = telemetry.Priority,
            ["Altitude"] = telemetry.Altitude,
            ["Values"] = telemetry.Values.OrderBy(value => value.Id)
                .Select(value => new { value.Id, Hex = value.Hex.ToUpperInvariant() })
        };
        if (quality != null) content["GpsQuality"] = quality;
        var payload = JsonSerializer.Serialize(content);
        await using var insert = Command(connection, transaction, """
            INSERT INTO public.tracknet_gps_io (mobile_id, time, source, payload)
            VALUES (@vehicle, @time, @source, CAST(@payload AS jsonb))
            ON CONFLICT DO NOTHING
            """,
            ("vehicle", vehicleId), ("time", time),
            ("source", telemetry.Source), ("payload", payload));
        await insert.ExecuteNonQueryAsync(ct);

        await using var check = Command(connection, transaction, """
            SELECT payload = CAST(@payload AS jsonb)
            FROM public.tracknet_gps_io
            WHERE mobile_id = @vehicle AND time = @time AND source = @source
            """,
            ("vehicle", vehicleId), ("time", time),
            ("source", telemetry.Source), ("payload", payload));
        if (await check.ExecuteScalarAsync(ct) is not true)
        {
            throw new InvalidDataException("Conflicting IO timestamp.");
        }
    }
}
