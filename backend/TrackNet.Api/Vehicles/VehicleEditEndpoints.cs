using Microsoft.AspNetCore.Antiforgery;
using TrackNet.Api.Authentication;
using TrackNet.Api.Users;
using TrackNet.Api.Monitoring;

namespace TrackNet.Api.Vehicles;

public static class VehicleEditEndpoints
{
    private static ModuleRights ModuleAccess(HttpContext http) =>
        UserRights.Parse(((CurrentUser)http.Items[typeof(CurrentUser)]!).Rights.GetRawText()).Modules;

    public static void MapVehicleEditing(this WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization("vehicles.read");
        api.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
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
                    var rights = UserRights.Parse(current.Rights.GetRawText()).Vehicles;
                    if (!rights.View || (http.Request.Method == "DELETE" ? !rights.Delete : !rights.Edit)) return Results.Forbid();
                    return await next(context);
                }, http.RequestAborted);
            }
            catch (ManagementException ex) { return Results.Json(new { message = ex.Message }, statusCode: ex.Status); }
        });
        api.MapGet("/vehicles/{id:int}/positions/deletion", async (int id, TrackNet.Api.Modules.PositionDeletion service, HttpContext http, CancellationToken ct) => Results.Ok(await service.Preview(Actor(http), id, false, ct))).RequireAuthorization("vehicles.delete")
            .WithTags("Vehicles").Produces<PositionPreview>();
        api.MapDelete("/vehicles/{id:int}/positions", async (int id, [Microsoft.AspNetCore.Mvc.FromBody] TrackNet.Api.Modules.PositionDeleteRequest input, TrackNet.Api.Modules.PositionDeletion service, HttpContext http, CancellationToken ct) => Results.Ok(await service.Delete(Actor(http), id, false, input, ct))).RequireAuthorization("vehicles.delete")
            .WithTags("Vehicles").Produces<PositionCount>();
        api.MapGet("/vehicles/{id:int}/edit", async (int id, VehicleEditor editor, HttpContext http, CancellationToken ct) => Results.Ok(await editor.Read(Actor(http), id, ct, ModuleAccess(http).View))).RequireAuthorization("vehicles.edit")
            .AllowApiKeys().WithTags("Vehicles").Produces<VehicleCard>();
        api.MapGet("/vehicle-groups/{id:int}/edit", async (int id, VehicleEditor editor, HttpContext http, CancellationToken ct) => Results.Ok(await editor.ReadGroup(Actor(http), id, ct))).RequireAuthorization("vehicles.edit")
            .AllowApiKeys().WithTags("Vehicles").Produces<VersionedName>();
        api.MapPut("/vehicles/{id:int}", async (int id, VehicleUpdate input, VehicleEditor editor, HttpContext http, CancellationToken ct) =>
            Results.Ok(new { id = await editor.Save(Actor(http), id, input, ct, ModuleAccess(http)) })).RequireAuthorization("vehicles.edit")
            .AllowApiKeys().WithTags("Vehicles").Produces<SavedId>();
        api.MapPut("/vehicle-groups/{id:int}", async (int id, VehicleGroupUpdate input, VehicleEditor editor, HttpContext http, CancellationToken ct) =>
            Results.Ok(new { id = await editor.SaveGroup(Actor(http), id, input, ct) })).RequireAuthorization("vehicles.edit")
            .AllowApiKeys().WithTags("Vehicles").Produces<SavedId>();
        api.MapGet("/vehicles/{id:int}/fuel-calibration", async (int id, FuelCalibration calibration, HttpContext http, CancellationToken ct) => Results.Ok(await calibration.Read(Actor(http), id, ct))).RequireAuthorization("vehicles.edit")
            .AllowApiKeys().WithTags("Vehicles").Produces<FuelCalibrationCard>();
        api.MapPut("/vehicles/{id:int}/fuel-calibration", async (int id, FuelCalibrationUpdate input, FuelCalibration calibration, HttpContext http, CancellationToken ct) => Results.Ok(await calibration.Save(Actor(http), id, input, ct))).RequireAuthorization("vehicles.edit")
            .AllowApiKeys().WithTags("Vehicles").Produces<FuelCalibrationCard>();
        api.MapGet("/vehicles/{id:int}/photo", async (int id, VehicleEditor editor, HttpContext http, CancellationToken ct) =>
        {
            http.Response.Headers["X-Content-Type-Options"] = "nosniff";
            var photo = await editor.ReadPhoto(Actor(http), id, ct);
            return photo is null ? Results.NoContent() : Results.File(photo.Value.Bytes, photo.Value.ContentType);
        })
            .AllowApiKeys().WithTags("Vehicles").Produces(200).Produces(204);
        api.MapGet("/vehicles/{id:int}/deletion", async (int id, VehicleEditor editor, HttpContext http, CancellationToken ct) =>
            Results.Ok(await editor.Deletion(Actor(http), id, false, ct))).RequireAuthorization("vehicles.delete")
            .AllowApiKeys().WithTags("Vehicles").Produces<VersionedName>();
        api.MapGet("/vehicle-groups/{id:int}/deletion", async (int id, VehicleEditor editor, HttpContext http, CancellationToken ct) =>
            Results.Ok(await editor.Deletion(Actor(http), id, true, ct))).RequireAuthorization("vehicles.delete")
            .AllowApiKeys().WithTags("Vehicles").Produces<VersionedName>();
        api.MapDelete("/vehicles/{id:int}", async (int id, HttpContext http, VehicleEditor editor, CancellationToken ct) =>
        { await editor.Delete(Actor(http), id, false, http.Request.Headers["If-Match"].ToString(), ct); return Results.NoContent(); }).RequireAuthorization("vehicles.delete")
            .AllowApiKeys().WithTags("Vehicles").Produces(204);
        api.MapDelete("/vehicle-groups/{id:int}", async (int id, HttpContext http, VehicleEditor editor, CancellationToken ct) =>
        { await editor.Delete(Actor(http), id, true, http.Request.Headers["If-Match"].ToString(), ct); return Results.NoContent(); }).RequireAuthorization("vehicles.delete")
            .AllowApiKeys().WithTags("Vehicles").Produces(204);
    }
    private static int Actor(HttpContext http) => ((CurrentUser)http.Items[typeof(CurrentUser)]!).Id;
}
