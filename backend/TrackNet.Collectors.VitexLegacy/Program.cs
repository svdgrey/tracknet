using System.Net;
using Npgsql;
using TrackNet.Gps;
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
        builder.Services.AddSingleton<IGpsStore>(services => new PostgresGpsStore(
            services.GetRequiredService<NpgsqlDataSource>(),
            zone,
            createPartitions));
        builder.Services.AddSingleton<CollectorConnections>();
        builder.Services.AddSingleton<LegacySession>();
        builder.Services.AddSingleton(services => new GpsHealthCheck(services.GetRequiredService<NpgsqlDataSource>(), requireTelemetry: true));
        builder.Services.AddHealthChecks().AddCheck<GpsHealthCheck>("gps-database");
        builder.Services.AddHostedService(services => new TcpCollector(IPAddress.Parse(builder.Configuration["Receiver:Address"] ?? "127.0.0.1"), builder.Configuration.GetValue("Receiver:Port", 5029), services.GetRequiredService<LegacySession>().Run, services.GetRequiredService<ILogger<TcpCollector>>()));
        var app = builder.Build(); app.MapDefaultEndpoints(); app.MapCollectorConnections(); app.Run();
    }
}
