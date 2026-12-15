using Microsoft.EntityFrameworkCore;
using TrackNet.Api.Authentication;
using TrackNet.Api.Users;

namespace TrackNet.Api.Vehicles;

public static class VehicleEndpoints
{
    public static void AddVehicleReading(this IServiceCollection services)
    {
        services.AddScoped<VehicleReader>();
        services.AddScoped<VehicleEditor>();
        services.AddAuthorization(options => options.AddPolicy("vehicles.delete", policy => policy.RequireAuthenticatedUser()
            .RequireAssertion(context => context.Resource is HttpContext http && http.Items[typeof(CurrentUser)] is CurrentUser user &&
                UserRights.Parse(user.Rights.GetRawText()).Vehicles is { View: true, Delete: true })));
        services.AddAuthorization(options => options.AddPolicy("vehicles.edit", policy => policy.RequireAuthenticatedUser()
            .RequireAssertion(context => context.Resource is HttpContext http && http.Items[typeof(CurrentUser)] is CurrentUser user &&
                UserRights.Parse(user.Rights.GetRawText()).Vehicles is { View: true, Edit: true })));
        services.AddAuthorization(options => options.AddPolicy("vehicles.read", policy => policy.RequireAuthenticatedUser()
            .RequireAssertion(context => context.Resource is HttpContext http &&
                http.Items[typeof(CurrentUser)] is CurrentUser user && UserRights.Parse(user.Rights.GetRawText()).Vehicles.View)));
    }

    public static void MapVehicleReading(this WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization("vehicles.read");
        api.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(context);
        });
        api.MapGet("/vehicles", List)
            .AllowApiKeys().WithTags("Vehicles").Produces<VehicleRow[]>();
        api.MapGet("/vehicles/{id:int}", async (int id, VehicleReader reader, HttpContext http, CancellationToken ct) =>
        {
            var row = await reader.Find(Actor(http), id, ct);
            return row is null ? Results.NotFound() : Results.Ok(ShowModule(http) ? row : row with { Module = null });
        })
            .AllowApiKeys().WithTags("Vehicles").Produces<VehicleRow>();
        api.MapGet("/vehicle-groups", async (VehicleReader reader, HttpContext http, CancellationToken ct) =>
            Results.Ok(await reader.Groups(Actor(http), ct)))
            .AllowApiKeys().WithTags("Vehicles").Produces<VehicleGroupRow[]>();
        api.MapGet("/vehicle-groups/{id:int}/vehicles", async (int id, VehicleReader reader, HttpContext http, CancellationToken ct) =>
            await List(id, reader, http, ct))
            .AllowApiKeys().WithTags("Vehicles").Produces<VehicleRow[]>();
    }

    private static bool ShowModule(HttpContext http) =>
        UserRights.Parse(((CurrentUser)http.Items[typeof(CurrentUser)]!).Rights.GetRawText()).Modules.View;
    private static int Actor(HttpContext http) => ((CurrentUser)http.Items[typeof(CurrentUser)]!).Id;
    private static async Task<IResult> List(int? groupId, VehicleReader reader, HttpContext http, CancellationToken ct)
    {
        var userId = Actor(http);
        if (groupId.HasValue && !await reader.VisibleGroups(userId).AnyAsync(g => g.Id == groupId.Value, ct))
            return Results.NotFound(); // Hidden and nonexistent groups are indistinguishable.
        var rows = await reader.List(userId, groupId, ct);
        return Results.Ok(ShowModule(http) ? rows : rows.Select(r => r with { Module = null }).ToArray());
    }
}
