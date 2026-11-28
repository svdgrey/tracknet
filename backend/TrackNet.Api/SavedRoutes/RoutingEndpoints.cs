using Microsoft.AspNetCore.Antiforgery;
using TrackNet.Api.Authentication;
using TrackNet.Api.Users;

namespace TrackNet.Api.SavedRoutes;

public static class RoutingEndpoints
{
    public static void AddRoadRouting(this IServiceCollection services) => services.AddHttpClient<OsrmClient>(client =>
    {
        client.Timeout = TimeSpan.FromSeconds(15);
        client.MaxResponseContentBufferSize = 8_000_000;
    }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });

    public static void MapRoadRouting(this WebApplication app)
    {
        app.MapPost("/api/routing/route", async (RoadRequest input, OsrmClient osrm, IUserDirectory directory, IAntiforgery antiforgery, HttpContext http, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            try
            {
                try { await antiforgery.ValidateRequestAsync(http); }
                catch (AntiforgeryValidationException) { return Results.BadRequest(new { message = "Оновіть сторінку та повторіть спробу." }); }
                var actor = (CurrentUser)http.Items[typeof(CurrentUser)]!;
                var result = await osrm.Calculate(input, ct);
                var current = await directory.FindEnabledAsync(actor.Id, ct);
                if (current == null || current.SessionVersion != actor.SessionVersion) return Results.Unauthorized();
                if (!UserRights.Parse(current.Rights.GetRawText()).Map.View) return Results.Forbid();
                return Results.Ok(result);
            }
            catch (ManagementException ex) { return Results.Json(new { message = ex.Message }, statusCode: ex.Status); }
        }).RequireAuthorization("map.read");
    }
}
