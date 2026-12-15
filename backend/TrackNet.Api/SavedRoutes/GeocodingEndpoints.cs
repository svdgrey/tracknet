using Microsoft.AspNetCore.Antiforgery;
using TrackNet.Api.Authentication;
using TrackNet.Api.Users;

namespace TrackNet.Api.SavedRoutes;

public static class GeocodingEndpoints
{
    public static void AddAddressSearch(this IServiceCollection services) => services.AddHttpClient<NominatimClient>(client =>
    {
        client.Timeout = TimeSpan.FromSeconds(15);
        client.MaxResponseContentBufferSize = 2_000_000;
        client.DefaultRequestHeaders.UserAgent.ParseAdd("TrackNet/1.0");
    }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });

    public static void MapAddressSearch(this WebApplication app)
    {
        app.MapPost("/api/geocoding/search", async (AddressQuery input, NominatimClient geocoder, IUserDirectory directory, IAntiforgery antiforgery, HttpContext http, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            try
            {
                try { await antiforgery.ValidateBrowserRequestAsync(http); }
                catch (AntiforgeryValidationException) { return Results.BadRequest(new { message = "Оновіть сторінку та повторіть спробу." }); }
                var actor = (CurrentUser)http.Items[typeof(CurrentUser)]!;
                var result = await geocoder.Search(input, ct);
                var current = await directory.FindEnabledAsync(actor.Id, ct);
                if (current == null || current.SessionVersion != actor.SessionVersion) return Results.Unauthorized();
                if (!UserRights.Parse(current.Rights.GetRawText()).Map.View) return Results.Forbid();
                return Results.Ok(result);
            }
            catch (ManagementException ex) { return Results.Json(new { message = ex.Message }, statusCode: ex.Status); }
        }).RequireAuthorization("map.read")
            .AllowApiKeys().WithTags("Geocoding").Produces<AddressResult[]>();
    }
}
