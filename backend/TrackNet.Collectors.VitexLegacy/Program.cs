using TrackNet.Gps.Tracing;
using System.Net;
using Npgsql;
using TrackNet.Gps;
using TrackNet.Gps.Messaging;
using Vitex.Messages;
using TrackNet.ServiceDefaults;

namespace TrackNet.Collectors.VitexLegacy;

public static class LegacyProgram
{
    public static void Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args); builder.AddServiceDefaults();
        var zone = TimeZoneInfo.FindSystemTimeZoneById(builder.Configuration["Gps:LegacyTimeZone"] ?? throw new InvalidOperationException("Set Gps:LegacyTimeZone explicitly to the legacy database timezone."));
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(builder.Configuration.GetConnectionString("tracknet") ?? throw new InvalidOperationException("ConnectionStrings:tracknet is required.")));
        var createPartitions = builder.Configuration.GetValue("Gps:CreatePartitions", true);
        var quality = GpsQualityOptions.Read(builder.Configuration);
        builder.Services.AddSingleton<IGpsStore>(services => new PostgresGpsStore(
            services.GetRequiredService<NpgsqlDataSource>(),
            zone,
            createPartitions, messagingProtocol: "vitex-legacy", qualityOptions: quality));
        var answerWait = TimeSpan.FromSeconds(builder.Configuration.GetValue("Legacy:ConfigurationWaitSeconds", 20));
        if (answerWait <= TimeSpan.Zero || answerWait > TimeSpan.FromHours(1))
            throw new InvalidOperationException("Legacy:ConfigurationWaitSeconds must be in 1..3600.");
        // TimeWait is a byte (up to 255 seconds); the driver owns the precise wire deadline.
        builder.Services.AddCollectorMessaging(new MessageDeliveryOptions { CommandTimeout = TimeSpan.FromMinutes(5) });
        builder.Services.AddDeviceTracing("vitex-legacy", TraceWireFormat.Legacy, LegacyTrace.Inspect);
        builder.Services.AddSingleton<CollectorConnections>();
        builder.Services.AddSingleton(new LegacyHeartbeatOptions
        {
            AnswerWaitTime = answerWait
        });
        builder.Services.AddSingleton<LegacySession>();
        builder.Services.AddSingleton(services => new GpsHealthCheck(services.GetRequiredService<NpgsqlDataSource>(), requireTelemetry: true));
        builder.Services.AddHealthChecks().AddCheck<GpsHealthCheck>("gps-database");
        builder.Services.AddHostedService(services => new TcpCollector(IPAddress.Parse(builder.Configuration["Receiver:Address"] ?? "127.0.0.1"), builder.Configuration.GetValue("Receiver:Port", 5029), services.GetRequiredService<LegacySession>().Run, services.GetRequiredService<ILogger<TcpCollector>>(), trace: services.GetRequiredService<DeviceTraceHub>(),
            configuration: builder.Configuration));
        var app = builder.Build(); app.MapDefaultEndpoints(); app.MapCollectorConnections(); app.MapDeviceTrace(); app.Run();
    }
}
