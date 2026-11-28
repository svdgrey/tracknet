using Microsoft.AspNetCore.Antiforgery;
using TrackNet.Api.Authentication;
using TrackNet.Api.Users;

namespace TrackNet.Api.Vehicles;

public static class VehicleEditEndpoints
{
    public static void MapVehicleEditing(this WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization("vehicles.edit");
        api.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            try
            {
                if (http.Request.Method == "GET") return await next(context);
                try { await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http); }
                catch (AntiforgeryValidationException) { return Results.BadRequest(new { message = "Оновіть сторінку та повторіть спробу." }); }
                return await http.RequestServices.GetRequiredService<UserManagement>().Locked(async () =>
                {
                    var old = (CurrentUser)http.Items[typeof(CurrentUser)]!;
                    var current = await http.RequestServices.GetRequiredService<IUserDirectory>().FindEnabledAsync(old.Id, http.RequestAborted);
                    if (current is null || current.SessionVersion != old.SessionVersion) return (object)Results.Unauthorized();
                    var rights = UserRights.Parse(current.Rights.GetRawText()).Vehicles;
                    if (!rights.View || !rights.Edit) return Results.Forbid();
                    return await next(context);
                }, http.RequestAborted);
            }
            catch (ManagementException ex) { return Results.Json(new { message = ex.Message }, statusCode: ex.Status); }
        });
        api.MapGet("/vehicles/{id:int}/edit", async (int id, VehicleEditor editor, HttpContext http, CancellationToken ct) => Results.Ok(await editor.Read(Actor(http), id, ct)));
        api.MapGet("/vehicle-groups/{id:int}/edit", async (int id, VehicleEditor editor, HttpContext http, CancellationToken ct) => Results.Ok(await editor.ReadGroup(Actor(http), id, ct)));
        api.MapPut("/vehicles/{id:int}", async (int id, VehicleUpdate input, VehicleEditor editor, HttpContext http, CancellationToken ct) =>
        { await editor.Save(Actor(http), id, input, ct); return Results.NoContent(); });
        api.MapPut("/vehicle-groups/{id:int}", async (int id, VehicleGroupUpdate input, VehicleEditor editor, HttpContext http, CancellationToken ct) =>
        { await editor.SaveGroup(Actor(http), id, input, ct); return Results.NoContent(); });
    }
    private static int Actor(HttpContext http) => ((CurrentUser)http.Items[typeof(CurrentUser)]!).Id;
}
