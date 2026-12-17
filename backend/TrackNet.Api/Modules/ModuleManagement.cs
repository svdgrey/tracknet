using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using TrackNet.Api.Users;
using TrackNet.Api.Vehicles;
using TrackNet.Data;
using TrackNet.Data.Entities;

namespace TrackNet.Api.Modules;

public sealed record ModuleFields(string? SerialNo, string? Imei, int? VehicleId, string? Manufacturer = null, string? DeviceName = null, bool AcceptData = true);
public sealed record ModuleUpdate(ModuleFields Data, string Version);
public sealed class ModuleManagement(TrackNetDbContext db, VehicleReader vehicles, IDataProtectionProvider protection, ModuleConnections? connections = null)
{
    private readonly IDataProtector tokens = protection.CreateProtector("TrackNet.ModuleEdit.v1");
    public Task<bool> IsSystem(int actor, CancellationToken ct) => db.Principals.AnyAsync(p => p.Id == actor && p.Enabled && p.Group != null && p.Group.System, ct);
    public async Task RequireSystem(int actor, CancellationToken ct)
    { if (!await IsSystem(actor, ct)) throw new ManagementException(403, "Керувати модулями може лише системний адміністратор."); }
    // Older databases do not have module.type. JSON lookup preserves it where present
    // without referring to a possibly absent SQL column or modifying the legacy schema.
    private IQueryable<Module> Visible(int actor) => db.Modules.FromSqlRaw("""
        SELECT m.id, false AS state, m.switch_time, m.version, m.serial_no, m.imei, m.update_time,
               (to_jsonb(m)->>'type')::numeric AS type,
               to_jsonb(m)->>'manufacturer' AS manufacturer, to_jsonb(m)->>'device_name' AS device_name,
               COALESCE((to_jsonb(m)->>'accept_data')::boolean, true) AS accept_data
        FROM public.module AS m
        """).AsNoTracking().Where(m =>
        db.Principals.Any(p => p.Id == actor && p.Enabled && p.Group != null && p.Group.System) || vehicles.VisibleVehicles(actor).Any(v => v.ModuleId == m.Id));
    private static ManagementException Missing() => new(404, "Модуль не знайдено або він недоступний.");
    public async Task<object> List(int actor, CancellationToken ct)
    {
        var online = connections == null ? [] : await connections.Read(ct);
        var rows = await Visible(actor).OrderBy(m => m.SerialNo).ThenBy(m => m.Id).ToArrayAsync(ct);
        var linked = await vehicles.VisibleVehicles(actor).Where(v => v.ModuleId != null).Select(v => new { v.Id, v.Name, v.ModuleId }).ToArrayAsync(ct);
        return new { canManage = await IsSystem(actor, ct), items = rows.Select(m => new { m.Id, m.SerialNo, m.Imei, m.Manufacturer, m.DeviceName, m.AcceptData, state = m.AcceptData && online.Contains(m.Id), m.SwitchTime, m.UpdateTime, m.Version, m.Type,
            vehicles = linked.Where(v => v.ModuleId == m.Id).Select(v => new { v.Id, v.Name }) }) };
    }
    private async Task<object> Snapshot(Module row, CancellationToken ct) => new { row.SerialNo, row.Imei, row.Manufacturer, row.DeviceName, row.AcceptData,
        vehicles = await db.Vehicles.Where(v => v.ModuleId == row.Id).OrderBy(v => v.Id).Select(v => v.Id).ToArrayAsync(ct) };
    private string Value(int actor, string kind, int id, object snapshot) => $"{actor}:{kind}:{id}:{Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(snapshot)))}";
    private string Token(int actor, string kind, int id, object snapshot) => tokens.Protect(Value(actor, kind, id, snapshot));
    private void Check(int actor, string kind, int id, object snapshot, string? token)
    {
        try { if (token is not null && token.Length < 4096 && tokens.Unprotect(token) == Value(actor, kind, id, snapshot)) return; }
        catch (CryptographicException) { }
        throw new ManagementException(409, "Модуль або його призначення змінилися. Оновіть форму.");
    }
    public async Task<object> Read(int actor, int id, CancellationToken ct, bool includeSearch = false)
    {
        if (id == 0) await RequireSystem(actor, ct);
        var row = id == 0 ? new Module() : await Visible(actor).SingleOrDefaultAsync(m => m.Id == id, ct) ?? throw Missing();
        var online = connections == null ? [] : await connections.Read(ct);
        var assigned = id == 0 ? [] : await db.Vehicles.Where(v => v.ModuleId == id).OrderBy(v => v.Id).Select(v => v.Id).ToArrayAsync(ct);
        if (assigned.Length > 1 && !await IsSystem(actor, ct)) throw Missing();
        return new { data = new ModuleFields(row.SerialNo, row.Imei, assigned.Length == 1 ? assigned[0] : null, row.Manufacturer, row.DeviceName, row.AcceptData),
            version = Token(actor, "edit", id, await Snapshot(row, ct)), state = row.AcceptData && online.Contains(row.Id), row.SwitchTime, row.UpdateTime, firmware = row.Version, row.Type,
            assignmentConflict = assigned.Length > 1,
            vehicles = await VehicleReader.Options(vehicles.VisibleVehicles(actor)
                .Where(v => v.ModuleId == null || (id != 0 && v.ModuleId == id)), includeSearch, ct) };
    }
    public async Task<int> Save(int actor, int id, ModuleUpdate input, CancellationToken ct)
    {
        if (id == 0) await RequireSystem(actor, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (id != 0) await db.Database.ExecuteSqlAsync($"SELECT id FROM public.module WHERE id={id} FOR UPDATE", ct);
        var before = id == 0 ? new Module() : await Visible(actor).SingleOrDefaultAsync(m => m.Id == id, ct) ?? throw Missing();
        Check(actor, "edit", id, await Snapshot(before, ct), input.Version);
        var data = input.Data;
        if (id <= 0) throw new ManagementException(400, "Пристрої реєструються колекторами автоматично.");
        if (data is null || data.SerialNo != before.SerialNo || data.Imei != before.Imei || data.Manufacturer != before.Manufacturer || data.DeviceName != before.DeviceName)
            throw new ManagementException(400, "Відомості пристрою змінюються лише колектором.");
        var assigned = id == 0 ? [] : await db.Vehicles.Where(v => v.ModuleId == id).Select(v => v.Id).ToArrayAsync(ct);
        if (assigned.Length > 1 || (id != 0 && await db.Database.SqlQuery<bool>($"SELECT EXISTS(SELECT 1 FROM public.mobile WHERE module_id={id} AND tableoid <> 'public.vehicle'::regclass) AS \"Value\"").SingleAsync(ct)))
            throw new ManagementException(409, "Модуль має неоднозначне призначення. Спочатку перевірте картки транспорту.");
        if (data.VehicleId.HasValue)
        {
            await db.Database.ExecuteSqlAsync($"SELECT id FROM public.vehicle WHERE id={data.VehicleId} FOR UPDATE", ct);
            var target = await vehicles.VisibleVehicles(actor).SingleOrDefaultAsync(v => v.Id == data.VehicleId, ct) ?? throw Missing();
            if (target.ModuleId != null && (id == 0 || target.ModuleId != id)) throw new ManagementException(409, "Транспорту вже призначено інший модуль. Спочатку зніміть його призначення.");
        }
        await db.Modules.Where(m => m.Id == id).ExecuteUpdateAsync(s => s.SetProperty(m => m.AcceptData, data.AcceptData), ct);
        if (!assigned.SequenceEqual(data.VehicleId.HasValue ? [data.VehicleId.Value] : []))
        {
            await db.Vehicles.Where(v => v.ModuleId == id).ExecuteUpdateAsync(s => s.SetProperty(v => v.ModuleId, (int?)null), ct);
            if (data.VehicleId.HasValue) await db.Vehicles.Where(v => v.Id == data.VehicleId).ExecuteUpdateAsync(s => s.SetProperty(v => v.ModuleId, (int?)id), ct);
        }
        await tx.CommitAsync(ct); return id;
    }
    private async Task<Module> DeletionTarget(int actor, int id, CancellationToken ct)
    {
        var visible = vehicles.VisibleVehicles(actor);
        // Deletion detaches every vehicle, so visibility of just one assignment is insufficient.
        return await Visible(actor).Where(m => m.Id == id &&
            !db.Vehicles.Any(v => v.ModuleId == m.Id && !visible.Any(allowed => allowed.Id == v.Id)))
            .SingleOrDefaultAsync(ct) ?? throw Missing();
    }

    public async Task<object> Deletion(int actor, int id, CancellationToken ct)
    {
        var row = await DeletionTarget(actor, id, ct);
        if (await db.Database.SqlQuery<bool>($"""SELECT EXISTS(SELECT 1 FROM public.mobile WHERE module_id={id} AND tableoid <> 'public.vehicle'::regclass) AS "Value" """).SingleAsync(ct))
            throw new ManagementException(409, "Модуль призначено іншому типу об’єкта. Спочатку зніміть це призначення.");
        return new { name = row.SerialNo, version = Token(actor, "delete", id, await Snapshot(row, ct)) };
    }
    public async Task Delete(int actor, int id, string version, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT id FROM public.module WHERE id={id} FOR UPDATE", ct);
        await db.Database.ExecuteSqlAsync($"SELECT id FROM public.vehicle WHERE module_id={id} ORDER BY id FOR UPDATE", ct);
        var row = await DeletionTarget(actor, id, ct);
        Check(actor, "delete", id, await Snapshot(row, ct), version);
        if (await db.Database.SqlQuery<bool>($"""SELECT EXISTS(SELECT 1 FROM public.mobile WHERE module_id={id} AND tableoid <> 'public.vehicle'::regclass) AS "Value" """).SingleAsync(ct))
            throw new ManagementException(409, "Модуль призначено іншому типу об’єкта. Спочатку зніміть це призначення.");
        await db.Vehicles.Where(v => v.ModuleId == id).ExecuteUpdateAsync(s => s.SetProperty(v => v.ModuleId, (int?)null), ct);
        await db.Modules.Where(m => m.Id == id).ExecuteDeleteAsync(ct);
        await tx.CommitAsync(ct);
    }
}
