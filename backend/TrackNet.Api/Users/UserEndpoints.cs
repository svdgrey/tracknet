using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;
using TrackNet.Api.Authentication;
using TrackNet.Data;

namespace TrackNet.Api.Users;

public static class UserEndpoints
{
    public static void MapUserManagement(this WebApplication app)
    {
        var routes = app.MapGroup("/api/management");
        routes.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            var method = http.Request.Method;
            async Task<object?> Execute()
            {
                var user = http.Items[typeof(CurrentUser)] as CurrentUser;
                if (user is null) return Results.Unauthorized();
                if (method != "GET")
                {
                    var fresh = await http.RequestServices.GetRequiredService<IUserDirectory>().FindEnabledAsync(user.Id, http.RequestAborted);
                    if (fresh is null || fresh.SessionVersion != user.SessionVersion) return Results.Unauthorized();
                    user = fresh; http.Items[typeof(CurrentUser)] = fresh;
                }
                var rights = UserRights.Parse(user.Rights.GetRawText()).Users;
                if (!rights.View || (method == "DELETE" ? !rights.Delete : method != "GET" && !rights.Edit)) return Results.Forbid();
                if (method != "GET")
                {
                    try { await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http); }
                    catch (AntiforgeryValidationException) { return Results.BadRequest(new { message = "Оновіть сторінку та повторіть спробу." }); }
                }
                return await next(context);
            }
            try
            {
                // Recheck current permissions while holding the same lock as all management writes.
                return method == "GET" ? await Execute() : await http.RequestServices.GetRequiredService<UserManagement>().Locked(Execute, http.RequestAborted);
            }
            catch (ManagementException ex) { return Results.Json(new { message = ex.Message, userId = ex.UserId }, statusCode: ex.Status); }
            catch (DbUpdateException) { return Results.Conflict(new { message = "Зміна конфліктує з даними. Оновіть список і повторіть спробу." }); }
        });
        var keys = routes.MapGroup("/api-keys");
        keys.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var actor = (CurrentUser)http.Items[typeof(CurrentUser)]!;
            var db = http.RequestServices.GetRequiredService<TrackNetDbContext>();
            if (!await db.UserGroups.AnyAsync(g => g.Id == actor.GroupId && g.System, http.RequestAborted))
                return Results.Forbid();
            return await next(context);
        });
        keys.MapGet("", async (ApiKeys service, CancellationToken ct) => Results.Ok(await service.List(ct)))
            .WithTags("API keys").Produces<ApiKeyInfo[]>();
        keys.MapPost("", async (CreateApiKey input, ApiKeys service, HttpContext http, CancellationToken ct) =>
            Results.Ok(await service.Create(input, (CurrentUser)http.Items[typeof(CurrentUser)]!, ct)))
            .WithTags("API keys").Produces<IssuedApiKey>();
        keys.MapPut("/{keyId:guid}", async (Guid keyId, EditApiKey input, ApiKeys service, HttpContext http, CancellationToken ct) =>
        {
            await service.Update(keyId, input, (CurrentUser)http.Items[typeof(CurrentUser)]!, ct);
            return Results.NoContent();
        }).WithTags("API keys").Produces(204);
        keys.MapDelete("/{keyId:guid}", async (Guid keyId, ApiKeys service, CancellationToken ct) =>
        {
            await service.Revoke(keyId, ct);
            return Results.NoContent();
        }).WithTags("API keys").Produces(204);
        routes.MapGet("/users", async (UserManagement service, CancellationToken ct) => Results.Ok(await service.Users.ToArrayAsync(ct)))
            .WithTags("User administration").Produces<UserView[]>();
        routes.MapGet("/options", async (TrackNetDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var actor = (CurrentUser)http.Items[typeof(CurrentUser)]!;
            var groups = await db.UserGroups.AsNoTracking().OrderBy(g => g.Name).ToArrayAsync(ct);
            var vehicles = db.VehicleGroups.AsNoTracking();
            if (!groups.Any(g => g.Id == actor.GroupId && g.System))
                vehicles = vehicles.Where(g => db.VehicleGroupVisibilities.Any(v => v.UserId == actor.Id && v.VehicleGroupId == g.Id));
            return Results.Ok(new { groups = groups.Select(g => new { g.Id, g.Name, g.System, g.VehiclePattern, Rights = UserRights.Parse(g.Rights, g.System) }),
                vehicleGroups = await vehicles.OrderBy(g => g.Name).Select(g => new { g.Id, g.Name }).ToArrayAsync(ct) });
        })
            .WithTags("User administration").Produces<ManagementOptions>();
        routes.MapGet("/users/{id:int}/visibility", async (int id, TrackNetDbContext db, CancellationToken ct) =>
            Results.Ok(await db.VehicleGroupVisibilities.Where(v => v.UserId == id).Select(v => v.VehicleGroupId).Distinct().ToArrayAsync(ct)))
            .WithTags("User administration").Produces<int[]>();
        routes.MapPut("/users/{id:int}", async (int id, UserEdit input, UserManagement service, HttpContext http, CancellationToken ct) =>
            Results.Ok(new { id = await service.SaveUser(id, input, (CurrentUser)http.Items[typeof(CurrentUser)]!, ct) }))
            .WithTags("User administration").Produces<SavedId>();
        routes.MapDelete("/users/{id:int}", async (int id, UserManagement service, HttpContext http, CancellationToken ct) =>
            { await service.DeleteUser(id, (CurrentUser)http.Items[typeof(CurrentUser)]!, ct); return Results.NoContent(); })
            .WithTags("User administration").Produces(204);
        routes.MapPut("/groups/{id:int}", async (int id, GroupEdit input, UserManagement service, HttpContext http, CancellationToken ct) =>
            Results.Ok(new { id = await service.SaveGroup(id, input, (CurrentUser)http.Items[typeof(CurrentUser)]!, ct) }))
            .WithTags("User administration").Produces<SavedId>();
        routes.MapDelete("/groups/{id:int}", async (int id, UserManagement service, HttpContext http, CancellationToken ct) =>
            { await service.DeleteGroup(id, (CurrentUser)http.Items[typeof(CurrentUser)]!, ct); return Results.NoContent(); })
            .WithTags("User administration").Produces(204);
    }
}
