using Npgsql;
using NpgsqlTypes;

namespace TrackNet.Data;

public sealed record PositionPoint(DateTime Time, int MobileId, int State, decimal? Latitude,
    decimal? Longitude, int? Speed, int? Direction, int? Satellites, int Distance)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool SegmentStart { get; init; }
}

public sealed record PositionPage(IReadOnlyList<PositionPoint> Points, bool HasMore);
public sealed record TelemetryPoint(DateTime Time, decimal? Latitude, decimal? Longitude, int? Speed, int? Satellites, int? Battery, int? Onboard);
public sealed record LastTelemetry(TelemetryPoint? Point, bool Ambiguous);

/// <summary>Reads the inherited position table and its monthly children without mapping millions of rows into EF.</summary>
public sealed class PositionReader(NpgsqlDataSource source)
{
    public async Task<LastTelemetry> ReadLastAsync(int vehicle, DateTime at, CancellationToken ct = default)
    {
        if (vehicle <= 0 || at.Kind != DateTimeKind.Unspecified) throw new ArgumentException("Use a visible vehicle and a legacy timestamp.");
        await using var command = source.CreateCommand("""
            SELECT time, latitude, longitude, speed, sattelits, analog_is2, analog_is3
            FROM public.position WHERE mobile_id=@vehicle AND time<=@at ORDER BY time DESC LIMIT 2
            """);
        command.Parameters.AddWithValue("vehicle",NpgsqlDbType.Integer,vehicle); command.Parameters.AddWithValue("at",NpgsqlDbType.Timestamp,at); command.CommandTimeout=30;
        await using var reader=await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return new(null,false);
        var point=new TelemetryPoint(reader.GetDateTime(0),reader.IsDBNull(1)?null:reader.GetDecimal(1),reader.IsDBNull(2)?null:reader.GetDecimal(2),
            reader.IsDBNull(3)?null:reader.GetInt32(3),reader.IsDBNull(4)?null:reader.GetInt32(4),reader.IsDBNull(5)?null:reader.GetInt32(5),reader.IsDBNull(6)?null:reader.GetInt32(6));
        return new(point,await reader.ReadAsync(ct) && reader.GetDateTime(0)==point.Time);
    }
    public Task<PositionPage> ReadHistoryAsync(int mobileId, DateTime from, DateTime until, CancellationToken cancellationToken = default) =>
        ReadCore(mobileId, from, until, 100000, cancellationToken);

    public async Task<PositionPage> ReadAsync(int mobileId, DateTime from, DateTime until,
        int limit = 1000, CancellationToken cancellationToken = default)
    {
        if (limit is < 1 or > 10000) throw new ArgumentOutOfRangeException(nameof(limit));
        return await ReadCore(mobileId, from, until, limit, cancellationToken);
    }
    private async Task<PositionPage> ReadCore(int mobileId, DateTime from, DateTime until, int limit, CancellationToken cancellationToken)
    {
        if (mobileId <= 0) throw new ArgumentOutOfRangeException(nameof(mobileId));
        // Legacy storage is timestamp without time zone. Do not guess the original server's zone.
        if (from.Kind != DateTimeKind.Unspecified || until.Kind != DateTimeKind.Unspecified)
            throw new ArgumentException("Legacy timestamps must have DateTimeKind.Unspecified.");
        if (until <= from || until - from > TimeSpan.FromDays(31))
            throw new ArgumentOutOfRangeException(nameof(until), "Use a positive interval of at most 31 days.");

        // Unmigrated legacy snapshots have no IO table and cannot contain resume markers.
        await using var check = source.CreateCommand("SELECT to_regclass('public.tracknet_gps_io') IS NOT NULL");
        var resume = await check.ExecuteScalarAsync(cancellationToken) is true
            ? """EXISTS (SELECT 1 FROM public.tracknet_gps_io io WHERE io.mobile_id=p.mobile_id AND io.time=p.time AND io.source='gps-antispoof' AND io.payload->>'Decision'='Resume')"""
            : "false";
        await using var command = source.CreateCommand($"""
            SELECT time, mobile_id, state, latitude, longitude, speed, direction, sattelits, distance, {resume}
            FROM public.position p
            WHERE mobile_id = @mobile AND time >= @from AND time < @until
            ORDER BY time
            LIMIT @limit
            """);
        command.Parameters.AddWithValue("mobile", NpgsqlDbType.Integer, mobileId);
        command.Parameters.AddWithValue("from", NpgsqlDbType.Timestamp, from);
        command.Parameters.AddWithValue("until", NpgsqlDbType.Timestamp, until);
        command.Parameters.AddWithValue("limit", NpgsqlDbType.Integer, limit + 1);
        command.CommandTimeout = 30;

        var points = new List<PositionPoint>(limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            if (points.Count == limit) return new(points, true);
            var distance = reader.GetInt32(8);
            // The incoming interval after unknown navigation cannot contribute
            // mileage. Keep the raw stored interval intact for repeat detection.
            if (points.Count > 0 && (points[^1].Latitude == null || points[^1].Longitude == null)) distance = 0;
            points.Add(new(reader.GetDateTime(0), reader.GetInt32(1), reader.GetInt32(2),
                reader.IsDBNull(3) ? null : reader.GetDecimal(3),
                reader.IsDBNull(4) ? null : reader.GetDecimal(4),
                reader.IsDBNull(5) ? null : reader.GetInt32(5),
                reader.IsDBNull(6) ? null : reader.GetInt32(6),
                reader.IsDBNull(7) ? null : reader.GetInt32(7), distance) { SegmentStart = reader.GetBoolean(9) });
        }
        return new(points, false);
    }
}
