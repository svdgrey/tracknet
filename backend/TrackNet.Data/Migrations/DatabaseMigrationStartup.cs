using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace TrackNet.Data.Migrations;

public static class DatabaseMigrationStartup
{
    public static IServiceCollection AddTrackNetMigrations(this IServiceCollection services,
        Func<IServiceProvider, NpgsqlDataSource?> source)
    {
        services.AddSingleton<IHostedService>(provider => new Startup(source(provider),
            provider.GetRequiredService<ILogger<DatabaseMigrator>>()));
        return services;
    }

    // StartingAsync completes before ANY hosted service StartAsync, even when
    // hosted services are configured to start concurrently. No TCP listener,
    // HTTP listener or background worker can run against the old schema.
    private sealed class Startup(NpgsqlDataSource? source, ILogger<DatabaseMigrator> logger) : IHostedLifecycleService
    {
        public async Task StartingAsync(CancellationToken ct)
        {
            if (source == null)
            {
                logger.LogWarning("Database migrations skipped: ConnectionStrings:tracknet is not configured.");
                return; // Preserve the existing API's database-free development mode.
            }
            await new DatabaseMigrator(source, logger).ApplyAsync(ct);
        }
        public Task StartAsync(CancellationToken ct) => Task.CompletedTask;
        public Task StartedAsync(CancellationToken ct) => Task.CompletedTask;
        public Task StoppingAsync(CancellationToken ct) => Task.CompletedTask;
        public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
        public Task StoppedAsync(CancellationToken ct) => Task.CompletedTask;
    }
}
