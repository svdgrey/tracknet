using TrackNet.Api.Authentication;
using TrackNet.Api.Users;

namespace TrackNet.Api.Monitoring;

public static class MonitoringEndpoints
{
    public static void AddMonitoring(this IServiceCollection services)
    {
        services.AddScoped<MonitoringReader>();
        services.AddScoped<HistoryReader>();
        services.AddScoped<GeozoneHistoryReader>();
        services.AddAuthorization(options => options.AddPolicy("map.read", policy => policy.RequireAuthenticatedUser()
            .RequireAssertion(context => context.Resource is HttpContext http && http.Items[typeof(CurrentUser)] is CurrentUser user &&
                UserRights.Parse(user.Rights.GetRawText()).Map.View)));
    }
    public static void MapMonitoring(this WebApplication app)
    {
        var api = app.MapGroup("/api/monitoring").RequireAuthorization("map.read");
        api.AddEndpointFilter(async (context, next) => { context.HttpContext.Response.Headers.CacheControl = "no-store"; return await next(context); });
        api.MapGet("", async (MonitoringReader reader, IUserDirectory directory, HttpContext http, CancellationToken ct) =>
        {
            var actor = (CurrentUser)http.Items[typeof(CurrentUser)]!;
            var result = await reader.Read(actor.Id, ct);
            var current = await directory.FindEnabledAsync(actor.Id, ct);
            if (current == null || current.SessionVersion != actor.SessionVersion) return Results.Unauthorized();
            if (!UserRights.Parse(current.Rights.GetRawText()).Map.View) return Results.Forbid();
            return Results.Ok(result);
        });
        api.MapGet("/vehicles/{id:int}/history", async (int id, string from, string to, HistoryReader history, IUserDirectory directory, HttpContext http, CancellationToken ct) =>
        {
            try
            {
                var actor = (CurrentUser)http.Items[typeof(CurrentUser)]!;
                var result = await history.Read(actor.Id, id, from, to, ct);
                // A long-running history query must not return data after session/rights revocation.
                var current = await directory.FindEnabledAsync(actor.Id, ct);
                if (current == null || current.SessionVersion != actor.SessionVersion) return Results.Unauthorized();
                if (!UserRights.Parse(current.Rights.GetRawText()).Map.View) return Results.Forbid();
                return Results.Ok(result);
            }
            catch (ManagementException ex) { return Results.Json(new { message = ex.Message }, statusCode: ex.Status); }
        });
        api.MapGet("/vehicles/{id:int}/geozone-history", async (int id, string from, string to, int? zoneId, GeozoneHistoryReader history, IUserDirectory directory, HttpContext http, CancellationToken ct) =>
        {
            try {
                var actor = (CurrentUser)http.Items[typeof(CurrentUser)]!;
                var result = await history.Read(actor.Id, id, from, to, zoneId, ct);
                var current = await directory.FindEnabledAsync(actor.Id, ct);
                if (current == null || current.SessionVersion != actor.SessionVersion) return Results.Unauthorized();
                if (!UserRights.Parse(current.Rights.GetRawText()).Map.View) return Results.Forbid();
                return Results.Ok(result);
            } catch (ManagementException ex) { return Results.Json(new { message = ex.Message }, statusCode: ex.Status); }
        });
        api.MapGet("/config", (IConfiguration configuration) => Results.Ok(new {
            tileUrl = configuration["Map:TileUrl"] ?? "https://tile.openstreetmap.org/{z}/{x}/{y}.png",
            attribution = configuration["Map:Attribution"] ?? "© OpenStreetMap contributors",
            attributionUrl = configuration["Map:AttributionUrl"] ?? "https://www.openstreetmap.org/copyright"
        }));
    }
}
