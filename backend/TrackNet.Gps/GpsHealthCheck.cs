using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;

namespace TrackNet.Gps;

public sealed class GpsHealthCheck(NpgsqlDataSource source, bool requireTelemetry = false) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        try
        {
            await using var command = source.CreateCommand("SELECT to_regclass('public.position') IS NOT NULL AND to_regclass('public.vehicle') IS NOT NULL AND to_regclass('public.module') IS NOT NULL" + (requireTelemetry ? " AND to_regclass('public.tracknet_gps_io') IS NOT NULL" : ""));
            command.CommandTimeout = 5;
            return await command.ExecuteScalarAsync(ct) is true ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy("Required GPS tables are missing.");
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException) { return HealthCheckResult.Unhealthy("GPS database is unavailable."); }
    }
}
