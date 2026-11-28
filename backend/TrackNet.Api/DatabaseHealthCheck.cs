using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;

namespace TrackNet.Api;

public sealed class DatabaseHealthCheck(LegacyDatabase database) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var source = database.Source;
        if (source is null) return HealthCheckResult.Unhealthy("not-configured");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            // Read-only probe, including fields inherited from mobile. No DDL or data changes.
            await using var command = source.CreateCommand("""
                SELECT id, name, module_id, latitude, longitude, direction,
                       latest_pos_time, speed, license_no
                FROM public.vehicle LIMIT 0
                """);
            await command.ExecuteNonQueryAsync(timeout.Token);
            return HealthCheckResult.Healthy("ready");
        }
        catch (PostgresException exception) when (exception.SqlState is "42P01" or "42703")
        {
            return HealthCheckResult.Unhealthy("schema-missing");
        }
        catch (Exception exception) when (exception is NpgsqlException or TimeoutException or OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy("unavailable");
        }
    }
}
