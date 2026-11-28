using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TrackNet.Api.Users;
using TrackNet.Data;
using TrackNet.Data.Entities;

namespace TrackNet.Api.Catalogs;

public sealed record CatalogUpdate(string? Value, string? Version);
public sealed record CatalogItem(int Id, string Value, string Version);
public sealed class CatalogManagement(TrackNetDbContext db, IDataProtectionProvider protection)
{
    private readonly IDataProtector tokens = protection.CreateProtector("TrackNet.Catalog.v1");
    public Task<bool> IsSystem(int actor, CancellationToken ct) => db.Principals.AnyAsync(p => p.Id == actor && p.Enabled && p.Group != null && p.Group.System, ct);
    private async Task RequireSystem(int actor, CancellationToken ct)
    { if (!await IsSystem(actor, ct)) throw new ManagementException(403, "Змінювати спільні довідники може лише системний адміністратор."); }
    public async Task<object> Names(int actor, CancellationToken ct) => new { canManage = await IsSystem(actor, ct), items = await db.CatalogNames.AsNoTracking().OrderBy(n => n.Id).Select(n => new { n.Id, n.Name, n.Locale, n.LocalizedName }).ToArrayAsync(ct) };
    private async Task RequireCatalog(int catalog, CancellationToken ct)
    { if (!await db.CatalogNames.AnyAsync(n => n.Id == catalog, ct)) throw new ManagementException(404, "Довідник не знайдено."); }
    private static string Snapshot(int actor, Catalog item) => JsonSerializer.Serialize(new { actor, item.Id, item.CatalogNameId, item.Value });
    private CatalogItem Item(int actor, Catalog item) => new(item.Id, item.Value, tokens.Protect(Snapshot(actor, item)));
    private void Check(int actor, Catalog item, string? version)
    {
        try { if (version is { Length: < 4096 } && tokens.Unprotect(version) == Snapshot(actor, item)) return; }
        catch (CryptographicException) { }
        throw new ManagementException(409, "Значення змінилося. Оновіть довідник і повторіть дію.");
    }
    public async Task<CatalogItem[]> List(int actor, int catalog, CancellationToken ct)
    {
        await RequireCatalog(catalog, ct);
        return (await db.Catalogs.AsNoTracking().Where(c => c.CatalogNameId == catalog).OrderBy(c => c.Value).ThenBy(c => c.Id).ToArrayAsync(ct)).Select(c => Item(actor, c)).ToArray();
    }
    public static string Validate(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > 200 || text.Any(char.IsControl)) throw new ManagementException(400, "Вкажіть значення від 1 до 200 символів без керівних символів.");
        return text;
    }
    public async Task<CatalogItem> Save(int actor, int catalog, int id, CatalogUpdate input, CancellationToken ct)
    {
        await RequireSystem(actor, ct); var text = Validate(input.Value);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Serialize duplicate checks across processes; no schema change or new index required.
        await db.Database.ExecuteSqlAsync($"SELECT id FROM public.catalog_name WHERE id={catalog} FOR UPDATE", ct);
        await RequireCatalog(catalog, ct);
        if (id != 0) await db.Database.ExecuteSqlAsync($"SELECT id FROM public.catalog WHERE id={id} FOR UPDATE", ct);
        var row = id == 0 ? new Catalog { CatalogNameId = catalog, Value = text } : await db.Catalogs.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id && c.CatalogNameId == catalog, ct) ?? throw new ManagementException(404, "Значення не знайдено.");
        if (id != 0) Check(actor, row, input.Version);
        if (await db.Catalogs.AnyAsync(c => c.CatalogNameId == catalog && c.Id != id && c.Value.Trim().ToLower() == text.ToLower(), ct)) throw new ManagementException(409, "Таке значення вже є в довіднику.");
        if (id == 0) { db.Catalogs.Add(row); await db.SaveChangesAsync(ct); db.Entry(row).State = EntityState.Detached; }
        else { await db.Catalogs.Where(c => c.Id == id).ExecuteUpdateAsync(s => s.SetProperty(c => c.Value, text), ct); row.Value = text; }
        await tx.CommitAsync(ct); return Item(actor, row);
    }
    public async Task Delete(int actor, int catalog, int id, string? version, CancellationToken ct)
    {
        await RequireSystem(actor, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT id FROM public.catalog_name WHERE id={catalog} FOR UPDATE", ct);
        await db.Database.ExecuteSqlAsync($"SELECT id FROM public.catalog WHERE id={id} FOR UPDATE", ct);
        var row = await db.Catalogs.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id && c.CatalogNameId == catalog, ct) ?? throw new ManagementException(404, "Значення не знайдено.");
        Check(actor, row, version);
        if (await db.Vehicles.AnyAsync(v => v.BrandId == id || v.TypeId == id || v.MotorcadeId == id || v.DeptId == id || v.AreaId == id || v.ColorId == id, ct)) throw Used();
        try { await db.Catalogs.Where(c => c.Id == id).ExecuteDeleteAsync(ct); await tx.CommitAsync(ct); }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ForeignKeyViolation) { throw Used(); }
    }
    private static ManagementException Used() => new(409, "Значення використовується. Спочатку змініть його в пов’язаних записах.");
}
