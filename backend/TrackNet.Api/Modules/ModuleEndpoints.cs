using Microsoft.AspNetCore.Antiforgery;
using TrackNet.Api.Authentication;
using TrackNet.Api.Users;

namespace TrackNet.Api.Modules;

public static class ModuleEndpoints
{
    public static void MapModules(this WebApplication app)
    {
        var api = app.MapGroup("/api/modules").RequireAuthorization("modules.read");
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
                    if (current is null || current.SessionVersion != old.SessionVersion) return (object)Results.Unauthorized();
                    var rights = UserRights.Parse(current.Rights.GetRawText()).Modules;
                    if (!rights.View || (http.Request.Method == "DELETE" ? !rights.Delete : !rights.Edit)) return Results.Forbid();
                    return await next(context);
                }, http.RequestAborted);
            }
            catch (ManagementException ex) { return Results.Json(new { message = ex.Message }, statusCode: ex.Status); }
        });
        api.MapGet("/{id:int}/positions/deletion", async (int id, TrackNet.Api.Modules.PositionDeletion service, HttpContext http, CancellationToken ct) => Results.Ok(await service.Preview(Actor(http), id, true, ct))).RequireAuthorization("modules.delete")
            .WithTags("Modules").Produces<PositionPreview>();
        api.MapDelete("/{id:int}/positions", async (int id, [Microsoft.AspNetCore.Mvc.FromBody] TrackNet.Api.Modules.PositionDeleteRequest input, TrackNet.Api.Modules.PositionDeletion service, HttpContext http, CancellationToken ct) => Results.Ok(await service.Delete(Actor(http), id, true, input, ct))).RequireAuthorization("modules.delete")
            .WithTags("Modules").Produces<PositionCount>();
        api.MapGet("", async (ModuleManagement service, HttpContext http, CancellationToken ct) => Results.Ok(await service.List(Actor(http), ct)))
            .AllowApiKeys().WithTags("Modules").Produces<ModuleDirectory>();
        api.MapGet("/{id:int}/edit", async (int id, ModuleManagement service, HttpContext http, CancellationToken ct) =>
        {
            var actor = (CurrentUser)http.Items[typeof(CurrentUser)]!;
            var rights = UserRights.Parse(actor.Rights.GetRawText());
            return Results.Ok(await service.Read(actor.Id, id, ct, rights.Map.View || rights.Vehicles.View));
        }).RequireAuthorization("modules.edit")
            .AllowApiKeys().WithTags("Modules").Produces<ModuleCard>();
        api.MapPut("/{id:int}", async (int id, ModuleUpdate input, ModuleManagement service, HttpContext http, CancellationToken ct) => Results.Ok(new { id = await service.Save(Actor(http), id, input, ct) })).RequireAuthorization("modules.edit")
            .AllowApiKeys().WithTags("Modules").Produces<SavedId>();
        api.MapGet("/{id:int}/deletion", async (int id, ModuleManagement service, HttpContext http, CancellationToken ct) => Results.Ok(await service.Deletion(Actor(http), id, ct))).RequireAuthorization("modules.delete")
            .AllowApiKeys().WithTags("Modules").Produces<VersionedName>();
        api.MapDelete("/{id:int}", async (int id, ModuleManagement service, HttpContext http, CancellationToken ct) => { await service.Delete(Actor(http), id, http.Request.Headers["If-Match"].ToString(), ct); return Results.NoContent(); }).RequireAuthorization("modules.delete")
            .AllowApiKeys().WithTags("Modules").Produces(204);
    }
    private static int Actor(HttpContext http) => ((CurrentUser)http.Items[typeof(CurrentUser)]!).Id;
}
