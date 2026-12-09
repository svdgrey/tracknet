using System.Net;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;
using TrackNet.Gps;
using TrackNet.Gps.Messaging;
using TrackNet.Gps.Tracing;
using TrackNet.ServiceDefaults;

namespace TrackNet.Collectors.Automate;

public static class AutomateProgram
{
    public static void Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.AddServiceDefaults();
        var options = builder.Configuration.GetSection("Automate").Get<AutomateOptions>() ?? new();
        var settings = options.SessionOptions();
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(
            builder.Configuration.GetConnectionString("tracknet")
            ?? throw new InvalidOperationException("ConnectionStrings:tracknet is required.")));
        builder.Services.AddSingleton<IDeviceRegistry>(services => new PostgresGpsStore(
            services.GetRequiredService<NpgsqlDataSource>(), settings.DeviceTimeZone,
            createPartitions: false, registrationScope: DeviceRegistrationScope.AllModules));
        builder.Services.AddSingleton<AutomatePersistence>();
        builder.Services.AddHostedService<InitializeRegistry>();
        builder.Services.AddCollectorMessaging();
        builder.Services.AddDeviceTracing(AutomateReceiver.Protocol,
            options.WireProfile == "Specification" ? TraceWireFormat.AutomateSpecification : TraceWireFormat.Automate,
            (bytes, _) => AutomateTrace.Inspect(bytes, settings.Profile));
        builder.Services.AddSingleton<CollectorConnections>();
        builder.Services.AddSingleton<AutomateReceiver>();
        builder.Services.AddHealthChecks().AddCheck<AutomateHealthCheck>("automate-database");
        builder.Services.AddHostedService(services => new TcpCollector(
            IPAddress.Parse(builder.Configuration["Receiver:Address"] ?? "127.0.0.1"),
            builder.Configuration.GetValue("Receiver:Port", 5031),
            services.GetRequiredService<AutomateReceiver>().Run,
            services.GetRequiredService<ILogger<TcpCollector>>(), "Automate", services.GetRequiredService<DeviceTraceHub>()));
        var app = builder.Build();
        app.MapDefaultEndpoints();
        app.MapCollectorConnections();
        app.MapDeviceTrace();
        app.Run();
    }

    private sealed class InitializeRegistry(AutomatePersistence store) : IHostedService
    {
        public Task StartAsync(CancellationToken ct) => store.Initialize(ct);
        public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
    }
}

public sealed class AutomateHealthCheck(NpgsqlDataSource source) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        try
        {
            await using var command = source.CreateCommand("""
                SELECT to_regclass('public.module') IS NOT NULL
                    AND to_regclass('public.mobile') IS NOT NULL
                    AND to_regclass('public.vehicle') IS NOT NULL
                    AND to_regclass('public.tracknet_device_inbox') IS NOT NULL
                    AND to_regclass('public.tracknet_device_outbox') IS NOT NULL
                """);
            command.CommandTimeout = 5;
            return await command.ExecuteScalarAsync(ct) is true
                ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy("Automate tables are missing.");
        }
        catch (Exception error) when (error is NpgsqlException or TimeoutException)
        {
            return HealthCheckResult.Unhealthy("Automate database is unavailable.");
        }
    }
}
