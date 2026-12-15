using Microsoft.AspNetCore.Antiforgery;
using TrackNet.Api.Authentication;
using TrackNet.Api.Users;

namespace TrackNet.Api.Geozones;

public static class GeozoneEndpoints
{
    public static void AddGeozones(this IServiceCollection services)
    {
        services.AddScoped<GeozoneManagement>();
    }
    public static void MapGeozones(this WebApplication app)
    {
        var api = app.MapGroup("/api/geozones").RequireAuthorization("geozones.read");
        api.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext; http.Response.Headers.CacheControl = "no-store";
            try
            {
                if (http.Request.Method == "GET") return await next(context);
                try { await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateBrowserRequestAsync(http); }
                catch (AntiforgeryValidationException) { return Results.BadRequest(new { message = "Оновіть сторінку та повторіть спробу." }); }
                return await http.RequestServices.GetRequiredService<UserManagement>().Locked(async () =>
                {
                    var old = (CurrentUser)http.Items[typeof(CurrentUser)]!;
                    var current = await http.RequestServices.GetRequiredService<IUserDirectory>().FindEnabledAsync(old.Id, http.RequestAborted);
                    if (current == null || current.SessionVersion != old.SessionVersion) return (object)Results.Unauthorized();
                    var rights = UserRights.Parse(current.Rights.GetRawText()).Geozones;
                    if (!rights.View || (http.Request.Method == "DELETE" ? !rights.Delete : !rights.Edit)) return Results.Forbid();
                    return await next(context);
                }, http.RequestAborted);
            }
            catch (ManagementException ex) { return Results.Json(new { message = ex.Message }, statusCode: ex.Status); }
        });
        api.MapGet("", async (GeozoneManagement service, CancellationToken ct) => Results.Ok(await service.List(ct)))
            .AllowApiKeys().WithTags("Geozones").Produces<NamedItem[]>();
        api.MapGet("/{id:int}", async (int id, GeozoneManagement service, HttpContext http, CancellationToken ct) => Results.Ok(await service.Read(Actor(http), id, ct)))
            .AllowApiKeys().WithTags("Geozones").Produces<ZoneCard>();
        api.MapPut("/{id:int}", async (int id, GeozoneUpdate input, GeozoneManagement service, HttpContext http, CancellationToken ct) => Results.Ok(new { id = await service.Save(Actor(http), id, input, ct) })).RequireAuthorization("geozones.edit")
            .AllowApiKeys().WithTags("Geozones").Produces<SavedId>();
        api.MapDelete("/{id:int}", async (int id, GeozoneManagement service, HttpContext http, CancellationToken ct) => { await service.Delete(Actor(http), id, http.Request.Headers["If-Match"].ToString(), ct); return Results.NoContent(); }).RequireAuthorization("geozones.delete")
            .AllowApiKeys().WithTags("Geozones").Produces(204);
    }
    private static int Actor(HttpContext http) => ((CurrentUser)http.Items[typeof(CurrentUser)]!).Id;
}
