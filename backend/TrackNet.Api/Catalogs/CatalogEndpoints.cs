using Microsoft.AspNetCore.Antiforgery;
using TrackNet.Api.Authentication;
using TrackNet.Api.Users;

namespace TrackNet.Api.Catalogs;

public static class CatalogEndpoints
{
    public static void MapCatalogs(this WebApplication app)
    {
        var api = app.MapGroup("/api/catalogs").RequireAuthorization("vehicles.read");
        api.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext; http.Response.Headers.CacheControl = "no-store";
            try
            {
                if (http.Request.Method == "GET")
                {
                    var result = await next(context);
                    var actor = (CurrentUser)http.Items[typeof(CurrentUser)]!;
                    var current = await http.RequestServices.GetRequiredService<IUserDirectory>().FindEnabledAsync(actor.Id, http.RequestAborted);
                    if (current == null || current.SessionVersion != actor.SessionVersion) return Results.Unauthorized();
                    return UserRights.Parse(current.Rights.GetRawText()).Vehicles.View ? result : Results.Forbid();
                }
                try { await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateBrowserRequestAsync(http); }
                catch (AntiforgeryValidationException) { return Results.BadRequest(new { message = "Оновіть сторінку та повторіть спробу." }); }
                return await http.RequestServices.GetRequiredService<UserManagement>().Locked(async () =>
                {
                    var old = (CurrentUser)http.Items[typeof(CurrentUser)]!;
                    var current = await http.RequestServices.GetRequiredService<IUserDirectory>().FindEnabledAsync(old.Id, http.RequestAborted);
                    if (current is null || current.SessionVersion != old.SessionVersion) return (object)Results.Unauthorized();
                    var rights = UserRights.Parse(current.Rights.GetRawText()).Vehicles;
                    if (!rights.View || (http.Request.Method == "DELETE" ? !rights.Delete : !rights.Edit)) return Results.Forbid();
                    return await next(context);
                }, http.RequestAborted);
            }
            catch (ManagementException ex) { return Results.Json(new { message = ex.Message }, statusCode: ex.Status); }
        });
        api.MapGet("", async (CatalogManagement service, HttpContext http, CancellationToken ct) => Results.Ok(await service.Names(Actor(http), ct)))
            .AllowApiKeys().WithTags("Catalogs").Produces<CatalogDirectory>();
        api.MapGet("/{catalog:int}", async (int catalog, CatalogManagement service, HttpContext http, CancellationToken ct) => Results.Ok(await service.List(Actor(http), catalog, ct)))
            .AllowApiKeys().WithTags("Catalogs").Produces<CatalogItem[]>();
        api.MapPut("/{catalog:int}/{id:int}", async (int catalog, int id, CatalogUpdate input, CatalogManagement service, HttpContext http, CancellationToken ct) => Results.Ok(await service.Save(Actor(http), catalog, id, input, ct))).RequireAuthorization("vehicles.edit")
            .AllowApiKeys().WithTags("Catalogs").Produces<CatalogItem>();
        api.MapDelete("/{catalog:int}/{id:int}", async (int catalog, int id, CatalogManagement service, HttpContext http, CancellationToken ct) => { await service.Delete(Actor(http), catalog, id, http.Request.Headers["If-Match"].ToString(), ct); return Results.NoContent(); }).RequireAuthorization("vehicles.delete")
            .AllowApiKeys().WithTags("Catalogs").Produces(204);
    }
    private static int Actor(HttpContext http) => ((CurrentUser)http.Items[typeof(CurrentUser)]!).Id;
}
