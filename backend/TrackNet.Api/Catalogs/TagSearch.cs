using Microsoft.EntityFrameworkCore;
using TrackNet.Api.Authentication;
using TrackNet.Api.Users;
using TrackNet.Api.Vehicles;
using TrackNet.Data;

namespace TrackNet.Api.Catalogs;

public sealed record SearchTag(string Value, string Display);

public sealed class TagSearch(TrackNetDbContext db, VehicleReader visibility)
{
    public async Task<SearchTag[]> Suggest(int actor, string query, CancellationToken ct)
    {
        query = query.Trim();
        if (query.Length == 0) return [];
        if (query.Length > 200) throw new ManagementException(400, "Пошуковий запит надто довгий.");
        var vehicles = visibility.VisibleVehicles(actor);
        var term = query.ToLower();
        // Suggestions are catalog values used by visible vehicles, never the unrestricted catalog.
        var rows = await db.Catalogs.AsNoTracking().Where(c => c.Value.ToLower().Contains(term) &&
            vehicles.Any(v => v.BrandId == c.Id || v.TypeId == c.Id || v.MotorcadeId == c.Id || v.DeptId == c.Id || v.AreaId == c.Id))
            .Select(c => new { c.Value, Display = (c.CatalogName.LocalizedName ?? c.CatalogName.Name) + ": " + c.Value })
            .Distinct().OrderBy(c => c.Display).Take(20).ToArrayAsync(ct);
        return rows.Select(c => new SearchTag(c.Value, c.Display)).ToArray();
    }
}

public static class TagSearchEndpoints
{
    public static void MapTagSearch(this WebApplication app)
    {
        app.MapGet("/api/catalog/search", async (string q, TagSearch search, IUserDirectory directory, HttpContext http, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var actor = (CurrentUser)http.Items[typeof(CurrentUser)]!;
            static bool Allowed(CurrentUser user) { var rights = UserRights.Parse(user.Rights.GetRawText()); return rights.Map.View || rights.Vehicles.View; }
            if (!Allowed(actor)) return Results.Forbid();
            try
            {
                var result = await search.Suggest(actor.Id, q, ct);
                var current = await directory.FindEnabledAsync(actor.Id, ct);
                if (current is null || current.SessionVersion != actor.SessionVersion) return Results.Unauthorized();
                if (!Allowed(current)) return Results.Forbid();
                return Results.Ok(result);
            }
            catch (ManagementException ex) { return Results.Json(new { message = ex.Message }, statusCode: ex.Status); }
        }).RequireAuthorization()
            .AllowApiKeys().WithTags("Catalogs").Produces<SearchTag[]>();
    }
}
