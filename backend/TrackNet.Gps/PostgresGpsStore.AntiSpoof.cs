using System.Collections.Concurrent;
using System.Text.Json;
using Npgsql;

namespace TrackNet.Gps;

public sealed partial class PostgresGpsStore
{
    // Only blocked vehicles need an in-memory previous (untrusted) fix. The
    // vehicle row lock serializes decisions. A rollback discards the snapshot.
    private readonly ConcurrentDictionary<int, GpsAntiSpoof> activeFilters = new();

    private sealed class Screening(GpsAntiSpoof live, DateTime? watermark)
    {
        public GpsAntiSpoof Live { get; } = live;
        public DateTime? Watermark { get; set; } = watermark;
        public GpsAntiSpoof? Archive { get; set; }
    }

    private async Task<Screening> BeginScreening(NpgsqlConnection db, NpgsqlTransaction tx, int id, CancellationToken ct)
    {
        await using var query = Command(db, tx, """
            SELECT latest_pos_time, latitude, longitude,
                (SELECT time FROM public.tracknet_gps_io
                 WHERE mobile_id=@id AND time > v.latest_pos_time AND source='gps-antispoof'
                 ORDER BY time DESC LIMIT 1)
            FROM public.vehicle v WHERE id=@id
            """, ("id", id));
        await using var row = await query.ExecuteReaderAsync(ct);
        var filter = new GpsAntiSpoof(qualitySettings.AntiSpoof);
        if (!await row.ReadAsync(ct) || row.IsDBNull(0) || row.IsDBNull(1) || row.IsDBNull(2))
            return new(filter, null);
        var anchor = new TrackFix(row.GetDateTime(0), row.GetDecimal(1), row.GetDecimal(2), 0);
        if (qualityPolicy.CoordinateError(anchor.Latitude, anchor.Longitude) != null)
            return new(filter, null);
        var active = !row.IsDBNull(3);
        var last = active ? row.GetDateTime(3) : anchor.Time;
        if (active && activeFilters.TryGetValue(id, out var cached) &&
            cached.LastTime == last && cached.AnchorTime == anchor.Time)
            return new(cached.Snapshot(), last);
        filter.Seed(anchor, active);
        return new(filter, last);
    }

    private async Task<FixDecision> Screen(NpgsqlConnection db, NpgsqlTransaction tx, int id,
        Screening batch, TrackFix fix, GpsRecord record, CancellationToken ct)
    {
        var filter = batch.Live;
        if (fix.Time <= batch.Watermark)
        {
            // Replays must not advance recovery, reinsert a rejected point or
            // restore a device-supplied distance at an existing segment break.
            await using var lookup = Command(db, tx, """
                SELECT payload->>'Decision' FROM public.tracknet_gps_io
                WHERE mobile_id=@id AND time=@time AND source='gps-antispoof'
                """, ("id", id), ("time", fix.Time));
            if (await lookup.ExecuteScalarAsync(ct) is string decision)
                return Enum.Parse<FixDecision>(decision);
            if (await FindDuplicatePosition(db, tx, id, fix.Time, record, ct) != null)
            {
                batch.Archive = null;
                return FixDecision.Accept;
            }
            // Delayed archive packets have their own chronological context.
            if (batch.Archive == null)
            {
                batch.Archive = new(qualitySettings.AntiSpoof);
                await using var seed = Command(db, tx, """
                    SELECT time, latitude, longitude FROM public.position
                    WHERE mobile_id=@id AND time < @time AND latitude IS NOT NULL AND longitude IS NOT NULL
                    ORDER BY time DESC LIMIT 1
                    """, ("id", id), ("time", fix.Time));
                await using var prior = await seed.ExecuteReaderAsync(ct);
                if (await prior.ReadAsync(ct))
                    batch.Archive.Seed(new(prior.GetDateTime(0), prior.GetDecimal(1), prior.GetDecimal(2), 0), false);
            }
            filter = batch.Archive;
        }
        else batch.Watermark = fix.Time;

        var result = filter.Evaluate(fix);
        if (result == FixDecision.Accept) return result;
        if (result == FixDecision.Unordered) throw new InvalidDataException("Unexpected GPS order.");

        // Legacy and GL200 embed the entire GPS packet in IO value 0.
        // Store only decoded inputs, never the suspect coordinates or raw frame.
        if (result != FixDecision.Resume && record.Telemetry is { Source: "teltonika" or "itrack-a1" } io)
            await SaveTelemetry(db, tx, id, fix.Time, io, null, ct);
        var payload = JsonSerializer.Serialize(new
        {
            Decision = result.ToString(),
            Inputs = result == FixDecision.Resume ? null : record.LegacyInputs
        });
        await using var mark = Command(db, tx, """
            INSERT INTO public.tracknet_gps_io(mobile_id,time,source,payload)
            VALUES (@id,@time,'gps-antispoof',CAST(@payload AS jsonb))
            """, ("id", id), ("time", fix.Time), ("payload", payload));
        await mark.ExecuteNonQueryAsync(ct);
        return result;
    }
}
