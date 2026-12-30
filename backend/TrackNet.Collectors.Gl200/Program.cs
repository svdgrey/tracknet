using TrackNet.Gps.Tracing;
using System.Net;
using Npgsql;
using TrackNet.Gps;
using TrackNet.Gps.Messaging;
using TrackNet.ServiceDefaults;

namespace TrackNet.Collectors.Gl200;

public static class Gl200Program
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
            createPartitions, messagingProtocol: "gl200", qualityOptions: quality));
        builder.Services.AddCollectorMessaging();
        builder.Services.AddDeviceTracing("gl200", TraceWireFormat.Gl200, Gl200Trace.Inspect);
        builder.Services.AddSingleton<CollectorConnections>();
        builder.Services.AddSingleton<Gl200Session>();
        builder.Services.AddSingleton(services => new GpsHealthCheck(services.GetRequiredService<NpgsqlDataSource>(), requireTelemetry: true));
        builder.Services.AddHealthChecks().AddCheck<GpsHealthCheck>("gps-database");
        builder.Services.AddHostedService(services => new TcpCollector(IPAddress.Parse(builder.Configuration["Receiver:Address"] ?? "127.0.0.1"), builder.Configuration.GetValue("Receiver:Port", 5030), services.GetRequiredService<Gl200Session>().Run, services.GetRequiredService<ILogger<TcpCollector>>(), trace: services.GetRequiredService<DeviceTraceHub>(),
            configuration: builder.Configuration));
        var app = builder.Build(); app.MapDefaultEndpoints(); app.MapCollectorConnections(); app.MapDeviceTrace(); app.Run();
    }
}
