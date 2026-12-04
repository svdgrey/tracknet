using Npgsql;
using System.Text.Json;

namespace TrackNet.Gps;

public sealed class PostgresGpsStore(NpgsqlDataSource source, TimeZoneInfo legacyZone, bool createPartitions = false) : IGpsStore
{
    private static string Column(GpsIdentity identity) => identity.Kind switch { IdentityKind.Imei => "imei", IdentityKind.SerialNumber => "serial_no", _ => throw new InvalidDataException("Unknown identity kind.") };
    private static void ValidateIdentity(GpsIdentity identity)
    { if (string.IsNullOrWhiteSpace(identity.Value) || identity.Value.Length > 200 || identity.Value.Any(char.IsControl)) throw new InvalidDataException("Invalid device identity."); }
    public async Task<GpsDevice?> Resolve(GpsIdentity identity, CancellationToken ct)
    {
        ValidateIdentity(identity);
        await using var connection = await source.OpenConnectionAsync(ct);
        return await Resolve(connection, null, identity, ct);
    }
    private static NpgsqlCommand Command(NpgsqlConnection connection, NpgsqlTransaction? tx, string sql, params (string Name, object Value)[] args)
    {
        var command = new NpgsqlCommand(sql, connection, tx) { CommandTimeout = 30 };
        foreach (var (name, value) in args) command.Parameters.AddWithValue(name, value);
        return command;
    }
    private static async Task<GpsDevice?> Resolve(NpgsqlConnection connection, NpgsqlTransaction? tx, GpsIdentity identity, CancellationToken ct)
    {
        await using var command = Command(connection, tx, $"SELECT m.id, v.id FROM public.module m LEFT JOIN public.vehicle v ON v.module_id=m.id WHERE m.{Column(identity)}=@key AND COALESCE((to_jsonb(m)->>'accept_data')::boolean,true) AND NOT EXISTS(SELECT 1 FROM public.mobile other WHERE other.module_id=m.id AND other.tableoid<>'public.vehicle'::regclass) ORDER BY m.id,v.id LIMIT 2", ("key", identity.Value));
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        var device = new GpsDevice(identity, reader.GetInt32(0), reader.IsDBNull(1) ? null : reader.GetInt32(1));
        return await reader.ReadAsync(ct) ? null : device;
    }
    public async Task Save(GpsDevice device, GpsRecord[] records, CancellationToken ct)
    {
        ValidateIdentity(device.Identity);
        if (records.Length is < 1 or > 255) throw new InvalidDataException("Invalid batch size.");
        foreach (var record in records) Validate(record);
        await using var connection = await source.OpenConnectionAsync(ct);
        if (createPartitions && device.VehicleId.HasValue)
        {
            if (await Resolve(connection, null, device.Identity, ct) != device) throw new InvalidDataException("Device assignment changed or is ambiguous.");
            // Prepare partitions before reading inherited position tables: avoids AccessShare-to-DDL lock upgrades.
            await using var prepare = await connection.BeginTransactionAsync(ct);
            foreach (var month in records.Select(r => TimeZoneInfo.ConvertTime(r.Time, legacyZone).DateTime).Select(t => new DateTime(t.Year,t.Month,1)).Distinct().Order())
                await EnsurePartition(connection, prepare, $"position_y{month.Year}m{month.Month}", month, ct);
            await prepare.CommitAsync(ct);
        }
        await using var tx = await connection.BeginTransactionAsync(ct);
        // Row locks also serialize independent collector processes and module reassignment in the API.
        await using (var locked = Command(connection, tx, "SELECT id FROM public.module WHERE id=@id FOR UPDATE", ("id", device.ModuleId))) await locked.ExecuteNonQueryAsync(ct);
        if(device.VehicleId.HasValue)
        await using (var locked = Command(connection, tx, "SELECT id FROM public.vehicle WHERE id=@id FOR UPDATE", ("id", device.VehicleId.Value))) await locked.ExecuteNonQueryAsync(ct);
        if (await Resolve(connection, tx, device.Identity, ct) != device) throw new InvalidDataException("Device assignment changed or is ambiguous.");
        if (!device.VehicleId.HasValue)
        {
            await tx.CommitAsync(ct); // Accept and acknowledge detached devices without writing positions or IO.
            return;
        }
        foreach (var record in records.OrderBy(r => r.Time))
        {
            var local = TimeZoneInfo.ConvertTime(record.Time, legacyZone).DateTime;
            var time = DateTime.SpecifyKind(new DateTime(local.Ticks - local.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Unspecified);
            if (record.Telemetry is { } telemetry) await SaveTelemetry(connection, tx, device.VehicleId.Value, time, telemetry, ct);
            // Different UTC instants can share a wall-clock time at DST fallback. Conflicts are rejected, never overwritten.
            await using (var duplicate = Command(connection, tx, """
                SELECT latitude,longitude,speed,direction,sattelits,distance FROM public.position WHERE mobile_id=@vehicle AND time=@time LIMIT 2
                """, ("vehicle", device.VehicleId.Value), ("time", time)))
            {
                await using var reader = await duplicate.ExecuteReaderAsync(ct);
                if (await reader.ReadAsync(ct))
                {
                    var same = record.Satellites == 0
                        ? reader.IsDBNull(0) && reader.IsDBNull(1) && reader.IsDBNull(2)
                        : !reader.IsDBNull(0) && !reader.IsDBNull(1) && reader.GetDecimal(0) == record.Latitude && reader.GetDecimal(1) == record.Longitude && (record.Speed == null ? reader.IsDBNull(2) : !reader.IsDBNull(2) && reader.GetInt32(2) == record.Speed);
                    same &= !reader.IsDBNull(3) && reader.GetInt32(3) == record.Direction && !reader.IsDBNull(4) && reader.GetInt32(4) == record.Satellites;
                    if (record.DistanceMeters.HasValue && record.Satellites > 0 && record.Speed.HasValue) same &= reader.GetInt32(5) == record.DistanceMeters.Value;
                    if (!same || await reader.ReadAsync(ct)) throw new InvalidDataException("Conflicting GPS timestamp.");
                    continue;
                }
            }
            var distance = record.Satellites > 0 && record.Speed.HasValue ? record.DistanceMeters ?? 0 : 0;
            await using (var previous = Command(connection, tx, "SELECT latest_pos_time,latitude,longitude FROM public.vehicle WHERE id=@vehicle", ("vehicle", device.VehicleId.Value)))
            {
                await using var reader = await previous.ExecuteReaderAsync(ct);
                if (await reader.ReadAsync(ct) && !reader.IsDBNull(0) && !reader.IsDBNull(1) && !reader.IsDBNull(2) && record.Satellites > 0 && record.Speed.HasValue && time > reader.GetDateTime(0) && time - reader.GetDateTime(0) <= TimeSpan.FromMinutes(15))
                    distance = record.DistanceMeters ?? Distance(reader.GetDecimal(1), reader.GetDecimal(2), record.Latitude, record.Longitude);
            }
            var table = $"position_y{time.Year}m{time.Month}"; // Identifier contains only validated DateTime digits.
            await EnsurePartition(connection, tx, table, time, ct);
            await using (var insert = Command(connection, tx, $"""
                INSERT INTO public.{table}(time,mobile_id,state,latitude,longitude,speed,direction,sattelits,distance,digital_im,digital_is,digital_os,analog_is1,analog_is2,analog_is3)
                VALUES(@time,@vehicle,@state,CASE WHEN @sat>0 THEN @lat ELSE NULL END,CASE WHEN @sat>0 THEN @lon ELSE NULL END,CASE WHEN @sat>0 THEN NULLIF(@speed,-1) ELSE NULL END,@direction,@sat,@distance,@mask,@inputs,@outputs,@analog1,@analog2,@analog3)
                """, ("time", time), ("vehicle", device.VehicleId.Value), ("state", record.LegacyInputs?.State ?? (record.Speed > 5 && record.Satellites > 0 ? 8192 : 0)), ("lat", record.Latitude), ("lon", record.Longitude), ("speed", record.Speed ?? -1), ("direction", record.Direction), ("sat", record.Satellites), ("distance", distance), ("mask", (int)(record.LegacyInputs?.Mask ?? 0)), ("inputs", (int)(record.LegacyInputs?.Inputs ?? 0)), ("outputs", (int)(record.LegacyInputs?.Outputs ?? 0)), ("analog1", (int)(record.LegacyInputs?.Analog1 ?? 0)), ("analog2", (int)(record.LegacyInputs?.Analog2 ?? 0)), ("analog3", (int)(record.LegacyInputs?.Analog3 ?? 0))))
                await insert.ExecuteNonQueryAsync(ct);
            await using (var update = Command(connection, tx, """
                UPDATE public.vehicle SET latitude=CASE WHEN @sat>0 THEN @lat ELSE NULL END, longitude=CASE WHEN @sat>0 THEN @lon ELSE NULL END,
                    speed=CASE WHEN @sat>0 THEN NULLIF(@speed,-1) ELSE NULL END, direction=@direction, latest_pos_time=@time
                WHERE id=@id AND (latest_pos_time IS NULL OR latest_pos_time<@time)
                """, ("id", device.VehicleId.Value), ("time", time), ("lat", record.Latitude), ("lon", record.Longitude), ("speed", record.Speed ?? -1), ("direction", record.Direction), ("sat", record.Satellites)))
                await update.ExecuteNonQueryAsync(ct);
        }
        await using (var update = Command(connection, tx, "UPDATE public.module SET update_time=@now WHERE id=@id", ("id", device.ModuleId), ("now", DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, legacyZone).DateTime, DateTimeKind.Unspecified)))) await update.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }
    private async Task EnsurePartition(NpgsqlConnection connection, NpgsqlTransaction tx, string table, DateTime time, CancellationToken ct)
    {
        await using var check = Command(connection, tx, "SELECT to_regclass(@name) IS NOT NULL", ("name", "public." + table));
        if ((bool)(await check.ExecuteScalarAsync(ct))!) return;
        if (!createPartitions) throw new InvalidOperationException("GPS month table is missing. Prepare it or enable Gps:CreatePartitions.");
        await using (var guard = Command(connection, tx, "SELECT pg_advisory_xact_lock(817364, 0)")) await guard.ExecuteNonQueryAsync(ct);
        if ((bool)(await check.ExecuteScalarAsync(ct))!) return;
        var first = new DateTime(time.Year, time.Month, 1); var next = first.AddMonths(1);
        // PostgreSQL 17 equivalent of legacy create_period_position_table (without removed WITH OIDS).
        await using var create = Command(connection, tx, FormattableString.Invariant($"""
            CREATE TABLE public.{table} (UNIQUE(time,mobile_id), CHECK(time >= TIMESTAMP '{first:yyyy-MM-dd}' AND time < TIMESTAMP '{next:yyyy-MM-dd}')) INHERITS(public.position);
            CREATE INDEX {table}_idx ON public.{table}(time DESC);
            CREATE RULE position_insert_y{time.Year}m{time.Month} AS ON INSERT TO public.position
                WHERE NEW.time >= TIMESTAMP '{first:yyyy-MM-dd}' AND NEW.time < TIMESTAMP '{next:yyyy-MM-dd}'
                DO INSTEAD INSERT INTO public.{table} VALUES(NEW.*);
            """));
        await create.ExecuteNonQueryAsync(ct);
    }
    private static async Task SaveTelemetry(NpgsqlConnection connection, NpgsqlTransaction tx, int vehicleId, DateTime time, GpsTelemetry telemetry, CancellationToken ct)
    {
        // Canonical order/casing makes repeats independent of IO grouping or order on the wire.
        var payload = JsonSerializer.Serialize(new
        {
            telemetry.EventId, telemetry.Priority, telemetry.Altitude,
            Values = telemetry.Values.OrderBy(v => v.Id).Select(v => new { v.Id, Hex = v.Hex.ToUpperInvariant() })
        });
        await using var insert = Command(connection, tx, """
            INSERT INTO public.tracknet_gps_io(mobile_id,time,source,payload)
            VALUES(@vehicle,@time,@source,CAST(@payload AS jsonb)) ON CONFLICT DO NOTHING
            """, ("vehicle", vehicleId), ("time", time), ("source", telemetry.Source), ("payload", payload));
        await insert.ExecuteNonQueryAsync(ct);
        await using var check = Command(connection, tx, """
            SELECT payload=CAST(@payload AS jsonb) FROM public.tracknet_gps_io
            WHERE mobile_id=@vehicle AND time=@time AND source=@source
            """, ("vehicle", vehicleId), ("time", time), ("source", telemetry.Source), ("payload", payload));
        if (await check.ExecuteScalarAsync(ct) is not true) throw new InvalidDataException("Conflicting IO timestamp.");
    }
    public static void Validate(GpsRecord record)
    {
        if (record.Time < new DateTimeOffset(2000,1,1,0,0,0,TimeSpan.Zero) || record.Time > DateTimeOffset.UtcNow.AddDays(1) || record.Latitude is < -90 or > 90 || record.Longitude is < -180 or > 180 || record.Direction is < 0 or > 360 || record.Speed is < 0 or > 65535 || record.Satellites is < 0 or > 255 || record.DistanceMeters is < 0)
            throw new InvalidDataException("Invalid GPS record.");
        if (record.Telemetry is { } telemetry)
        {
            if (string.IsNullOrEmpty(telemetry.Source) || telemetry.Source.Length > 64 || telemetry.Source.Any(c => !(c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_')) || telemetry.EventId is < 0 or > 65535 || telemetry.Priority is < 0 or > 2 || telemetry.Values == null || telemetry.Values.Count > 65535)
                throw new InvalidDataException("Invalid telemetry metadata.");
            var ids = new HashSet<int>(); var bytes = 0;
            foreach (var value in telemetry.Values)
            {
                if (value == null || value.Id is < 0 or > 65535 || !ids.Add(value.Id) || value.Hex == null || value.Hex.Length % 2 != 0 || value.Hex.Length > 131072 || value.Hex.Any(c => !Uri.IsHexDigit(c)))
                    throw new InvalidDataException("Invalid IO value.");
                bytes += value.Hex.Length / 2;
                if (bytes > 65536) throw new InvalidDataException("IO data exceeds record limit.");
            }
        }
    }
    public static int Distance(decimal lat1, decimal lon1, decimal lat2, decimal lon2)
    {
        const double radians = Math.PI / 180;
        var a = Math.Pow(Math.Sin((double)(lat2-lat1)*radians/2),2) + Math.Cos((double)lat1*radians)*Math.Cos((double)lat2*radians)*Math.Pow(Math.Sin((double)(lon2-lon1)*radians/2),2);
        return (int)Math.Round(6371000 * 2 * Math.Asin(Math.Sqrt(Math.Clamp(a,0,1))));
    }
}
