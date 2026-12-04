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

public sealed record ModuleFields(string? SerialNo, string? Imei, int? VehicleId);
public sealed record ModuleUpdate(ModuleFields Data, string Version);
public sealed class ModuleManagement(TrackNetDbContext db, VehicleReader vehicles, IDataProtectionProvider protection)
{
    private readonly IDataProtector tokens = protection.CreateProtector("TrackNet.ModuleEdit.v1");
    public Task<bool> IsSystem(int actor, CancellationToken ct) => db.Principals.AnyAsync(p => p.Id == actor && p.Enabled && p.Group != null && p.Group.System, ct);
    public async Task RequireSystem(int actor, CancellationToken ct)
    { if (!await IsSystem(actor, ct)) throw new ManagementException(403, "Керувати модулями може лише системний адміністратор."); }
    // Older databases do not have module.type. JSON lookup preserves it where present
    // without referring to a possibly absent SQL column or modifying the legacy schema.
    private IQueryable<Module> Visible(int actor) => db.Modules.FromSqlRaw("""
        SELECT m.id, m.state, m.switch_time, m.version, m.serial_no, m.imei, m.update_time,
               (to_jsonb(m)->>'type')::numeric AS type
        FROM public.module AS m
        """).AsNoTracking().Where(m =>
        db.Principals.Any(p => p.Id == actor && p.Enabled && p.Group != null && p.Group.System) || vehicles.VisibleVehicles(actor).Any(v => v.ModuleId == m.Id));
    private static ManagementException Missing() => new(404, "Модуль не знайдено або він недоступний.");
    public async Task<object> List(int actor, CancellationToken ct)
    {
        var rows = await Visible(actor).OrderBy(m => m.SerialNo).ThenBy(m => m.Id).ToArrayAsync(ct);
        var linked = await vehicles.VisibleVehicles(actor).Where(v => v.ModuleId != null).Select(v => new { v.Id, v.Name, v.ModuleId }).ToArrayAsync(ct);
        return new { canManage = await IsSystem(actor, ct), items = rows.Select(m => new { m.Id, m.SerialNo, m.Imei, m.State, m.SwitchTime, m.UpdateTime, m.Version, m.Type,
            vehicles = linked.Where(v => v.ModuleId == m.Id).Select(v => new { v.Id, v.Name }) }) };
    }
    private async Task<object> Snapshot(Module row, CancellationToken ct) => new { row.SerialNo, row.Imei,
        vehicles = await db.Vehicles.Where(v => v.ModuleId == row.Id).OrderBy(v => v.Id).Select(v => v.Id).ToArrayAsync(ct) };
    private string Value(int actor, string kind, int id, object snapshot) => $"{actor}:{kind}:{id}:{Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(snapshot)))}";
    private string Token(int actor, string kind, int id, object snapshot) => tokens.Protect(Value(actor, kind, id, snapshot));
    private void Check(int actor, string kind, int id, object snapshot, string? token)
    {
        try { if (token is not null && token.Length < 4096 && tokens.Unprotect(token) == Value(actor, kind, id, snapshot)) return; }
        catch (CryptographicException) { }
        throw new ManagementException(409, "Модуль або його призначення змінилися. Оновіть форму.");
    }
    public async Task<object> Read(int actor, int id, CancellationToken ct)
    {
        await RequireSystem(actor, ct);
        var row = id == 0 ? new Module() : await Visible(actor).SingleOrDefaultAsync(m => m.Id == id, ct) ?? throw Missing();
        var assigned = id == 0 ? [] : await db.Vehicles.Where(v => v.ModuleId == id).OrderBy(v => v.Id).Select(v => v.Id).ToArrayAsync(ct);
        return new { data = new ModuleFields(row.SerialNo, row.Imei, assigned.Length == 1 ? assigned[0] : null),
            version = Token(actor, "edit", id, await Snapshot(row, ct)), row.State, row.SwitchTime, row.UpdateTime, firmware = row.Version, row.Type,
            assignmentConflict = assigned.Length > 1,
            vehicles = await vehicles.VisibleVehicles(actor).Where(v => v.ModuleId == null || (id != 0 && v.ModuleId == id)).OrderBy(v => v.Name).Select(v => new { v.Id, v.Name }).ToArrayAsync(ct) };
    }
    public async Task<int> Save(int actor, int id, ModuleUpdate input, CancellationToken ct)
    {
        await RequireSystem(actor, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (id != 0) await db.Database.ExecuteSqlAsync($"SELECT id FROM public.module WHERE id={id} FOR UPDATE", ct);
        var before = id == 0 ? new Module() : await Visible(actor).SingleOrDefaultAsync(m => m.Id == id, ct) ?? throw Missing();
        Check(actor, "edit", id, await Snapshot(before, ct), input.Version);
        var data = input.Data;
        if (data is null || string.IsNullOrWhiteSpace(data.SerialNo) || data.SerialNo.Length > 200 || data.Imei?.Length > 200 ||
            (data.Imei != before.Imei && !string.IsNullOrWhiteSpace(data.Imei) && !Regex.IsMatch(data.Imei.Trim(), "^[0-9]{15}$")))
            throw new ManagementException(400, "Вкажіть серійний номер (до 200 символів) та IMEI з 15 цифр або залиште IMEI порожнім.");
        var serial = data.SerialNo.Trim(); var imei = string.IsNullOrWhiteSpace(data.Imei) ? null : data.Imei.Trim();
        if (await db.Modules.AnyAsync(m => m.Id != id && m.SerialNo != null && m.SerialNo.Trim().ToLower() == serial.ToLower(), ct) ||
            (imei != null && await db.Modules.AnyAsync(m => m.Id != id && m.Imei != null && m.Imei.Trim() == imei, ct)))
            throw new ManagementException(409, "Модуль із таким серійним номером або IMEI вже існує.");
        var assigned = id == 0 ? [] : await db.Vehicles.Where(v => v.ModuleId == id).Select(v => v.Id).ToArrayAsync(ct);
        if (assigned.Length > 1 || (id != 0 && await db.Database.SqlQuery<bool>($"SELECT EXISTS(SELECT 1 FROM public.mobile WHERE module_id={id} AND tableoid <> 'public.vehicle'::regclass) AS \"Value\"").SingleAsync(ct)))
            throw new ManagementException(409, "Модуль має неоднозначне призначення. Спочатку перевірте картки транспорту.");
        if (data.VehicleId.HasValue)
        {
            await db.Database.ExecuteSqlAsync($"SELECT id FROM public.vehicle WHERE id={data.VehicleId} FOR UPDATE", ct);
            var target = await vehicles.VisibleVehicles(actor).SingleOrDefaultAsync(v => v.Id == data.VehicleId, ct) ?? throw Missing();
            if (target.ModuleId != null && (id == 0 || target.ModuleId != id)) throw new ManagementException(409, "Транспорту вже призначено інший модуль. Спочатку зніміть його призначення.");
        }
        if (id == 0)
        {
            // Insert only editable fields; optional telemetry columns may not exist.
            id = (await db.Database.SqlQuery<int>($"""INSERT INTO public.module (serial_no, imei, state) VALUES ({serial}, {imei}, false) RETURNING id AS "Value" """).ToArrayAsync(ct)).Single();
        }
        else await db.Modules.Where(m => m.Id == id).ExecuteUpdateAsync(s => s.SetProperty(m => m.SerialNo, serial).SetProperty(m => m.Imei, imei), ct);
        if (!assigned.SequenceEqual(data.VehicleId.HasValue ? [data.VehicleId.Value] : []))
        {
            await db.Vehicles.Where(v => v.ModuleId == id).ExecuteUpdateAsync(s => s.SetProperty(v => v.ModuleId, (int?)null), ct);
            if (data.VehicleId.HasValue) await db.Vehicles.Where(v => v.Id == data.VehicleId).ExecuteUpdateAsync(s => s.SetProperty(v => v.ModuleId, (int?)id), ct);
        }
        await tx.CommitAsync(ct); return id;
    }
    private Task<bool> Assigned(int id, CancellationToken ct) => db.Database.SqlQuery<bool>($"SELECT EXISTS(SELECT 1 FROM public.mobile WHERE module_id={id}) AS \"Value\"").SingleAsync(ct);
    public async Task<object> Deletion(int actor, int id, CancellationToken ct)
    {
        await RequireSystem(actor, ct);
        var row = await Visible(actor).SingleOrDefaultAsync(m => m.Id == id, ct) ?? throw Missing();
        if (await Assigned(id, ct)) throw new ManagementException(409, "Спочатку зніміть призначення модуля транспорту.");
        return new { name = row.SerialNo, version = Token(actor, "delete", id, await Snapshot(row, ct)) };
    }
    public async Task Delete(int actor, int id, string version, CancellationToken ct)
    {
        await RequireSystem(actor, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT id FROM public.module WHERE id={id} FOR UPDATE", ct);
        var row = await Visible(actor).SingleOrDefaultAsync(m => m.Id == id, ct) ?? throw Missing();
        Check(actor, "delete", id, await Snapshot(row, ct), version);
        if (await Assigned(id, ct)) throw new ManagementException(409, "Спочатку зніміть призначення модуля транспорту.");
        await db.Modules.Where(m => m.Id == id).ExecuteDeleteAsync(ct);
        await tx.CommitAsync(ct);
    }
}
