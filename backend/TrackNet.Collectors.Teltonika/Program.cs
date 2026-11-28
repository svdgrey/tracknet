using System.Net;
using Npgsql;
using TrackNet.Gps;
using TrackNet.ServiceDefaults;

namespace TrackNet.Collectors.Teltonika;

public static class TeltonikaProgram
{
    public static void Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args); builder.AddServiceDefaults();
        var zone = TimeZoneInfo.FindSystemTimeZoneById(builder.Configuration["Gps:LegacyTimeZone"] ?? throw new InvalidOperationException("Set Gps:LegacyTimeZone explicitly to the legacy database timezone."));
        var source = NpgsqlDataSource.Create(builder.Configuration.GetConnectionString("tracknet") ?? throw new InvalidOperationException("ConnectionStrings:tracknet is required."));
        builder.Services.AddSingleton(source);
        builder.Services.AddSingleton<IGpsStore>(new PostgresGpsStore(source, zone, builder.Configuration.GetValue<bool>("Gps:CreatePartitions")));
        builder.Services.AddSingleton<TeltonikaSession>();
        builder.Services.AddHostedService(services => new TcpCollector(IPAddress.Parse(builder.Configuration["Receiver:Address"] ?? "127.0.0.1"), builder.Configuration.GetValue("Receiver:Port", 5027), services.GetRequiredService<TeltonikaSession>().Run, services.GetRequiredService<ILogger<TcpCollector>>()));
        var app = builder.Build(); app.MapDefaultEndpoints(); app.Run();
    }
}
