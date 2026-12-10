using Npgsql;

namespace TrackNet.Gps;

public sealed partial class PostgresGpsStore
{
    /// <summary>
    /// Repair an empty map location left by older collectors, or a cached location
    /// outside the configured habitat. Historical GPS rows remain unchanged.
    /// </summary>
    private async Task RestoreLastKnownPosition(NpgsqlConnection connection, NpgsqlTransaction transaction,
        int vehicleId, CancellationToken ct)
    {
        var area = qualitySettings.HabitatArea;
        await using var check = Command(connection, transaction, """
            SELECT latitude BETWEEN @south AND @north AND longitude BETWEEN @west AND @east
            FROM public.vehicle WHERE id = @id
            """, ("id", vehicleId), ("south", area.MinimumLatitude), ("north", area.MaximumLatitude),
            ("west", area.MinimumLongitude), ("east", area.MaximumLongitude));
        if (await check.ExecuteScalarAsync(ct) is true) return;

        // The vehicle row is already locked by Save. Only missing/unusable caches
        // need this history lookup; normal packets retain the cached point directly.
        await using var restore = Command(connection, transaction, """
            UPDATE public.vehicle AS v
            SET (latitude, longitude, direction) = (
                    SELECT p.latitude, p.longitude, p.direction
                    FROM public.position AS p
                    WHERE p.mobile_id = @id AND p.time <= @latest AND p.time >= @earliest
                      AND p.latitude BETWEEN @south AND @north
                      AND p.longitude BETWEEN @west AND @east
                      AND p.sattelits BETWEEN 1 AND 255
                      AND p.speed BETWEEN 0 AND @maxSpeed
                      AND p.direction BETWEEN 0 AND 360
                    ORDER BY p.time DESC LIMIT 1),
                speed = NULL
            WHERE v.id = @id
            """, ("id", vehicleId),
            ("latest", ToPositionTime(clock.GetUtcNow().AddSeconds(qualitySettings.MaxFutureSeconds))),
            ("earliest", ToPositionTime(new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero))),
            ("south", area.MinimumLatitude), ("north", area.MaximumLatitude),
            ("west", area.MinimumLongitude), ("east", area.MaximumLongitude),
            ("maxSpeed", qualitySettings.MaxSpeedKmh ?? 65535));
        await restore.ExecuteNonQueryAsync(ct);
    }
}
