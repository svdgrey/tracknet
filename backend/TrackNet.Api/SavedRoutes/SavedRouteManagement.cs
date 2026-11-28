using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using TrackNet.Api.Users;
using TrackNet.Data;
using TrackNet.Data.Entities;

namespace TrackNet.Api.SavedRoutes;

public sealed record SavedRouteUpdate(string Name, string Data, string Version);
public sealed class SavedRouteManagement(TrackNetDbContext db, IDataProtectionProvider protection)
{
    private readonly IDataProtector tokens = protection.CreateProtector("TrackNet.SavedRoute.v1");
    private static ManagementException Missing() => new(404, "Маршрут не знайдено.");
    public async Task<object> List(CancellationToken ct) => await db.Routes.AsNoTracking().OrderBy(g => g.Name).ThenBy(g => g.Id).Select(g => new { g.Id, g.Name }).ToArrayAsync(ct);
    private async Task<TrackNet.Data.Entities.Route> Row(int id, CancellationToken ct) => id == 0 ? new TrackNet.Data.Entities.Route { Name = "Новий маршрут", Data = RouteWaypoints.Empty } : await db.Routes.AsNoTracking().SingleOrDefaultAsync(g => g.Id == id, ct) ?? throw Missing();
    private static string Value(int actor, TrackNet.Data.Entities.Route row) => $"{actor}:{row.Id}:{Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { row.Name, row.Data })))}";
    public async Task<object> Read(int actor, int id, CancellationToken ct)
    {
        var row = await Row(id, ct);
        return new { row.Id, row.Name, row.Data, version = tokens.Protect(Value(actor, row)) };
    }
    private void Check(int actor, TrackNet.Data.Entities.Route row, string? version)
    {
        try { if (version != null && version.Length < 4096 && tokens.Unprotect(version) == Value(actor, row)) return; }
        catch (CryptographicException) { }
        throw new ManagementException(409, "Маршрут змінився. Оновіть його перед збереженням або видаленням.");
    }
    public async Task<int> Save(int actor, int id, SavedRouteUpdate input, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (id != 0) await db.Database.ExecuteSqlAsync($"SELECT id FROM public.route WHERE id={id} FOR UPDATE", ct);
        var before = await Row(id, ct); Check(actor, before, input.Version);
        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Length > 200) throw new ManagementException(400, "Вкажіть назву маршруту (до 200 символів).");
        RouteWaypoints.Validate(input.Data);
        var name = input.Name.Trim();
        if (id == 0) { var created = new TrackNet.Data.Entities.Route { Name = name, Data = input.Data }; db.Routes.Add(created); await db.SaveChangesAsync(ct); id = created.Id; }
        else await db.Routes.Where(g => g.Id == id).ExecuteUpdateAsync(s => s.SetProperty(g => g.Name, name).SetProperty(g => g.Data, input.Data), ct);
        await tx.CommitAsync(ct); return id;
    }
    public async Task Delete(int actor, int id, string version, CancellationToken ct)
    {
        if (id == 0) throw Missing();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT id FROM public.route WHERE id={id} FOR UPDATE", ct);
        Check(actor, await Row(id, ct), version);
        await db.Routes.Where(g => g.Id == id).ExecuteDeleteAsync(ct); await tx.CommitAsync(ct);
    }
}
