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
            SELECT latitude, longitude
            FROM public.vehicle WHERE id = @id
            """, ("id", vehicleId));
        await using (var row = await check.ExecuteReaderAsync(ct))
            if (await row.ReadAsync(ct) && !row.IsDBNull(0) && !row.IsDBNull(1)
                && qualityPolicy.CoordinateError(row.GetDecimal(0), row.GetDecimal(1)) == null) return;

        // The vehicle row is already locked by Save. Only missing/unusable caches
        // need this history lookup; normal packets retain the cached point directly.
        await using var restore = Command(connection, transaction, """
                    SELECT p.latitude, p.longitude, p.direction
                    FROM public.position AS p
                    WHERE p.mobile_id = @id AND p.time <= @latest AND p.time >= @earliest
                      AND p.latitude BETWEEN @south AND @north
                      AND p.longitude BETWEEN @west AND @east
                      AND p.sattelits BETWEEN 1 AND 255
                      AND p.speed BETWEEN 0 AND @maxSpeed
                      AND p.direction BETWEEN 0 AND 360
                      AND p.distance >= 0
                    ORDER BY p.time DESC
            """, ("id", vehicleId),
            ("latest", ToPositionTime(clock.GetUtcNow().AddSeconds(qualitySettings.MaxFutureSeconds))),
            ("earliest", ToPositionTime(new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero))),
            ("south", area.MinimumLatitude), ("north", area.MaximumLatitude),
            ("west", area.MinimumLongitude), ("east", area.MaximumLongitude),
            ("maxSpeed", qualitySettings.MaxSpeedKmh ?? 65535));
        (decimal Lat, decimal Lon, int Direction)? fix = null;
        await using (var rows = await restore.ExecuteReaderAsync(ct))
        {
            while (await rows.ReadAsync(ct))
            {
                var lat = rows.GetDecimal(0);
                var lon = rows.GetDecimal(1);
                if (qualityPolicy.CoordinateError(lat, lon) != null) continue;
                fix = (lat, lon, rows.GetInt32(2));
                break;
            }
        }
        await using var update = Command(connection, transaction, """
            UPDATE public.vehicle SET latitude = @lat, longitude = @lon, direction = @direction, speed = NULL
            WHERE id = @id
            """, ("id", vehicleId), ("lat", (object?)fix?.Lat ?? DBNull.Value),
            ("lon", (object?)fix?.Lon ?? DBNull.Value), ("direction", (object?)fix?.Direction ?? DBNull.Value));
        await update.ExecuteNonQueryAsync(ct);
    }
}
