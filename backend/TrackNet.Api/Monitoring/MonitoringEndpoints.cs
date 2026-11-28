using TrackNet.Api.Authentication;
using TrackNet.Api.Users;

namespace TrackNet.Api.Monitoring;

public static class MonitoringEndpoints
{
    public static void AddMonitoring(this IServiceCollection services)
    {
        services.AddScoped<MonitoringReader>();
        services.AddAuthorization(options => options.AddPolicy("map.read", policy => policy.RequireAuthenticatedUser()
            .RequireAssertion(context => context.Resource is HttpContext http && http.Items[typeof(CurrentUser)] is CurrentUser user &&
                UserRights.Parse(user.Rights.GetRawText()).Map.View)));
    }
    public static void MapMonitoring(this WebApplication app)
    {
        var api = app.MapGroup("/api/monitoring").RequireAuthorization("map.read");
        api.AddEndpointFilter(async (context, next) => { context.HttpContext.Response.Headers.CacheControl = "no-store"; return await next(context); });
        api.MapGet("", async (MonitoringReader reader, HttpContext http, CancellationToken ct) =>
            Results.Ok(await reader.Read(((CurrentUser)http.Items[typeof(CurrentUser)]!).Id, ct)));
        api.MapGet("/config", (IConfiguration configuration) => Results.Ok(new {
            tileUrl = configuration["Map:TileUrl"] ?? "https://tile.openstreetmap.org/{z}/{x}/{y}.png",
            attribution = configuration["Map:Attribution"] ?? "© OpenStreetMap contributors",
            attributionUrl = configuration["Map:AttributionUrl"] ?? "https://www.openstreetmap.org/copyright"
        }));
    }
}
