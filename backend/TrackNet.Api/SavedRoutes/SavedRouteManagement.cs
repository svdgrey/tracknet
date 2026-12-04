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
    private readonly TrackNet.Api.Vehicles.VehicleReader visibility = new(db);
    private async Task CheckVisibility(int actor,string data,CancellationToken ct)
    {
        var ids=RouteComposition.Vehicles(data);
        if(ids.Length>0&&await visibility.VisibleVehicles(actor).CountAsync(v=>ids.Contains(v.Id),ct)!=ids.Length)throw Missing();
    }
    public async Task<object> List(int actor,CancellationToken ct)
    {
        var visible=await visibility.VisibleVehicles(actor).Select(v=>v.Id).ToHashSetAsync(ct);
        var rows=await db.Routes.AsNoTracking().OrderBy(r=>r.Name).ThenBy(r=>r.Id).Select(r=>new{r.Id,r.Name,r.Data}).ToArrayAsync(ct);
        return rows.Where(r=>RouteComposition.Vehicles(r.Data).All(visible.Contains)).Select(r=>new{r.Id,r.Name}).ToArray();
    }
    private async Task<TrackNet.Data.Entities.Route> Row(int id, CancellationToken ct) => id == 0 ? new TrackNet.Data.Entities.Route { Name = "Новий маршрут", Data = RouteWaypoints.Empty } : await db.Routes.AsNoTracking().SingleOrDefaultAsync(g => g.Id == id, ct) ?? throw Missing();
    private static string Value(int actor, TrackNet.Data.Entities.Route row) => $"{actor}:{row.Id}:{Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { row.Name, row.Data })))}";
    public async Task<object> Read(int actor, int id, CancellationToken ct)
    {
        var row = await Row(id, ct);await CheckVisibility(actor,row.Data,ct);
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
        var before = await Row(id, ct);await CheckVisibility(actor,before.Data,ct); Check(actor, before, input.Version);
        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Length > 200) throw new ManagementException(400, "Вкажіть назву маршруту (до 200 символів).");
        RouteWaypoints.Validate(input.Data);
        await CheckVisibility(actor,input.Data,ct);
        RouteComposition.PreserveOriginals(before.Data,input.Data);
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
        var row=await Row(id,ct);await CheckVisibility(actor,row.Data,ct);Check(actor,row,version);
        await db.Routes.Where(g => g.Id == id).ExecuteDeleteAsync(ct); await tx.CommitAsync(ct);
    }
}
