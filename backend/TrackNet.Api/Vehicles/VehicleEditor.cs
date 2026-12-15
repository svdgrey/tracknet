using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using TrackNet.Api.Users;
using TrackNet.Data;
using TrackNet.Data.Entities;

namespace TrackNet.Api.Vehicles;

public sealed record VehicleFields(string Name, string? ItNo, int? ModuleId, string? Vincode, string? LicenseNo,
    string? AssembleYear, string? DriverFullname, string? DriverPhone, string? DriverWorkTime,
    int? BrandId, int? TypeId, int? MotorcadeId, int? DeptId, int? AreaId, string? Notes, int ImageId, int[] GroupIds);
public sealed record PhotoChange(string? DataUrl, bool Remove = false);
public sealed record VehicleUpdate(VehicleFields Data, string Version, PhotoChange? Photo = null);
public sealed record VehicleGroupUpdate(string Name, string Version);

public sealed partial class VehicleEditor(TrackNetDbContext db, VehicleReader reader, IDataProtectionProvider protection)
{
    private readonly IDataProtector tokens = protection.CreateProtector("TrackNet.VehicleEdit.v1");
    private static readonly VehicleFields Empty = new("Нове ТС", null, null, null, null, null, null, null, null, null, null, null, null, null, null, 1, []);
    private async Task<object> Snapshot(int id, VehicleFields fields, CancellationToken ct) => new
    { fields, photoId = id == 0 ? null : await db.Vehicles.Where(v => v.Id == id).Select(v => v.ImageViewId).SingleAsync(ct) };
    private static ManagementException Missing() => new(404, "Запис не знайдено або він недоступний.");
    private Task<bool> IsSystem(int actor, CancellationToken ct) => db.Principals.AnyAsync(p => p.Id == actor && p.Enabled && p.Group != null && p.Group.System, ct);
    private async Task<VehicleFields> Fields(int actor, int id, CancellationToken ct)
    {
        var vehicle = await reader.VisibleVehicles(actor).Where(v => v.Id == id).SingleOrDefaultAsync(ct) ?? throw Missing();
        var groups = await db.VehicleGroupLinks.Where(l => l.VehicleId == id).Select(l => l.GroupId).Distinct().Order().ToArrayAsync(ct);
        return new(vehicle.Name, vehicle.ItNo, vehicle.ModuleId, vehicle.Vincode, vehicle.LicenseNo, vehicle.AssembleYear,
            vehicle.DriverFullname, vehicle.DriverPhone, vehicle.DriverWorkTime, vehicle.BrandId, vehicle.TypeId,
            vehicle.MotorcadeId, vehicle.DeptId, vehicle.AreaId, vehicle.Notes, vehicle.ImageId, groups);
    }
    private static string Fingerprint(object value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
    private string Version(int actor, string kind, int id, object value) => tokens.Protect($"{actor}:{kind}:{id}:{Fingerprint(value)}");
    private void CheckVersion(int actor, string kind, int id, object value, string? version)
    {
        try
        {
            if (version is not null && version.Length < 4096 && tokens.Unprotect(version) == $"{actor}:{kind}:{id}:{Fingerprint(value)}") return;
        }
        catch (CryptographicException) { }
        throw new ManagementException(409, "Запис змінився. Оновіть форму та повторіть зміни.");
    }
    public async Task<object> Read(int actor, int id, CancellationToken ct, bool showModule = true)
    {
        var fields = id == 0 ? Empty : await Fields(actor, id, ct);
        var system = await IsSystem(actor, ct);
        var groups = await reader.Groups(actor, ct);
        var visibleIds = groups.Select(g => g.Id).ToHashSet();
        var assignedModules = db.Database.SqlQuery<int>($"SELECT module_id AS \"Value\" FROM public.mobile WHERE module_id IS NOT NULL");
        var modules = db.Modules.AsNoTracking().Where(m => m.Id == fields.ModuleId ||
            (system && !assignedModules.Contains(m.Id)));
        return new { data = fields with { ModuleId = showModule ? fields.ModuleId : null, GroupIds = fields.GroupIds.Where(visibleIds.Contains).ToArray() },
            version = Version(actor, "vehicle", id, await Snapshot(id, fields, ct)), canManageAssignments = system, groups,
            photoUrl = id == 0 ? null : $"/api/vehicles/{id}/photo",
            modules = !showModule ? [] : await modules.OrderBy(m => m.SerialNo).Select(m => new { m.Id, name = m.SerialNo }).ToArrayAsync(ct),
            catalogs = await db.Catalogs.AsNoTracking().OrderBy(c => c.Value).Select(c => new { c.Id, name = c.Value, kind = c.CatalogName.Name }).ToArrayAsync(ct) };
    }
    public async Task<object> ReadGroup(int actor, int id, CancellationToken ct)
    {
        if (id == 0) return new { Name = "Нова Група", version = Version(actor, "group", 0, "") };
        var group = await reader.VisibleGroups(actor).SingleOrDefaultAsync(g => g.Id == id, ct) ?? throw Missing();
        return new { group.Name, version = Version(actor, "group", id, group.Name) };
    }
    public async Task<int> SaveGroup(int actor, int id, VehicleGroupUpdate input, CancellationToken ct)
    {
        if (id != 0 && !await reader.VisibleGroups(actor).AnyAsync(g => g.Id == id, ct)) throw Missing();
        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Length > 200) throw new ManagementException(400, "Вкажіть назву групи (до 200 символів).");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (id == 0)
        {
            if (actor < 0) throw new ManagementException(403, "Створення груп доступне лише користувачам.");
            CheckVersion(actor, "group", 0, "", input.Version);
            var created = new VehicleGroup { Name = input.Name.Trim() };
            db.VehicleGroups.Add(created); await db.SaveChangesAsync(ct);
            await db.Database.ExecuteSqlAsync($"INSERT INTO public.vehicle_group_visibility (user_id,vehicle_group_id) VALUES ({actor},{created.Id})", ct);
            await transaction.CommitAsync(ct);
            return created.Id;
        }
        await db.Database.ExecuteSqlAsync($"SELECT id FROM public.vehicle_group WHERE id = {id} FOR UPDATE", ct);
        var group = await reader.VisibleGroups(actor).SingleOrDefaultAsync(g => g.Id == id, ct) ?? throw Missing();
        CheckVersion(actor, "group", id, group.Name, input.Version);
        var name = input.Name.Trim();
        await db.VehicleGroups.Where(g => g.Id == id).ExecuteUpdateAsync(s => s.SetProperty(g => g.Name, name), ct);
        await transaction.CommitAsync(ct);
        return id;
    }
    public async Task<int> Save(int actor, int id, VehicleUpdate input, CancellationToken ct, ModuleRights? moduleAccess = null)
    {
        var creating = id == 0;
        if (actor < 0 && creating) throw new ManagementException(403, "Створення ТС доступне лише користувачам.");
        if (!creating && !await reader.VisibleVehicles(actor).AnyAsync(v => v.Id == id, ct)) throw Missing();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!creating) await db.Database.ExecuteSqlAsync($"SELECT id FROM public.vehicle WHERE id = {id} FOR UPDATE", ct);
        var before = creating ? Empty : await Fields(actor, id, ct);
        CheckVersion(actor, "vehicle", id, await Snapshot(id, before, ct), input.Version);
        var data = input.Data;
        if (data != null && moduleAccess != null && (!moduleAccess.View || !moduleAccess.Edit))
        {
            if (data.ModuleId != (moduleAccess.View ? before.ModuleId : null))
                throw new ManagementException(403, "Немає права змінювати GPS-модуль.");
            data = data with { ModuleId = before.ModuleId };
        }
        if (data is null || string.IsNullOrWhiteSpace(data.Name) || data.Name.Length > 200 || data.GroupIds is null || data.GroupIds.Length > 1000 ||
            new[] { data.ItNo, data.Vincode, data.LicenseNo, data.DriverFullname, data.DriverPhone }.Any(s => s?.Length > 200) || data.Notes?.Length > 10000 ||
            (data.AssembleYear != before.AssembleYear && !string.IsNullOrEmpty(data.AssembleYear) && !Regex.IsMatch(data.AssembleYear, "^[0-9]{4}$")) ||
            (data.DriverWorkTime != before.DriverWorkTime && !string.IsNullOrEmpty(data.DriverWorkTime) && !Regex.IsMatch(data.DriverWorkTime, "^([01][0-9]|2[0-3]):[0-5][0-9]-([01][0-9]|2[0-3]):[0-5][0-9](\\+1)?$")) ||
            (data.ImageId != before.ImageId && data.ImageId is < 1 or > 8))
            throw new ManagementException(400, "Перевірте поля форми, рік та режим роботи.");
        var system = await IsSystem(actor, ct);
        var groups = data.GroupIds.Distinct().Order().ToArray();
        if (!system)
        {
            var visible = await reader.VisibleGroups(actor).Select(g => g.Id).ToArrayAsync(ct);
            if (data.ModuleId != before.ModuleId || !groups.SequenceEqual(before.GroupIds.Where(visible.Contains)))
                throw new ManagementException(403, "Змінювати модуль і групи може лише системний адміністратор.");
            groups = before.GroupIds; // Preserve hidden memberships without exposing their identifiers.
        }
        else if (await db.VehicleGroups.CountAsync(g => groups.Contains(g.Id), ct) != groups.Length)
            throw new ManagementException(400, "Одну з груп більше не знайдено.");
        if (data.ModuleId != before.ModuleId && data.ModuleId.HasValue)
        {
            if (!await db.Modules.AnyAsync(m => m.Id == data.ModuleId, ct)) throw new ManagementException(400, "Модуль не знайдено.");
            if (await db.Database.SqlQuery<bool>($"SELECT EXISTS(SELECT 1 FROM public.mobile WHERE module_id={data.ModuleId}) AS \"Value\"").SingleAsync(ct))
                throw new ManagementException(409, "Модуль вже призначено іншому транспорту.");
        }
        foreach (var (value, previous, kind) in new[] { (data.BrandId, before.BrandId, "brand"), (data.TypeId, before.TypeId, "autotype"),
            (data.MotorcadeId, before.MotorcadeId, "motorcade"), (data.DeptId, before.DeptId, "department"), (data.AreaId, before.AreaId, "area") })
            if (value != previous && value.HasValue && !await db.Catalogs.AnyAsync(c => c.Id == value && c.CatalogName.Name == kind, ct))
                throw new ManagementException(400, "Значення не належить потрібному довіднику.");
        byte[]? photo = null;
        if (input.Photo is not null)
        {
            if (input.Photo.Remove && input.Photo.DataUrl is not null) throw new ManagementException(400, "Некоректна зміна фотографії.");
            if (!input.Photo.Remove) photo = VehiclePhotoCodec.ValidateUpload(input.Photo.DataUrl);
        }
        if (creating)
        {
            var created = new Vehicle { Name = data.Name.Trim(), ImageId = data.ImageId };
            db.Vehicles.Add(created); await db.SaveChangesAsync(ct); id = created.Id;
            // A regular creator can always find an ungrouped new vehicle without granting access to others.
            await db.Database.ExecuteSqlAsync($"INSERT INTO public.vehicle_visibility (user_id,vehicle_id) VALUES ({actor},{id})", ct);
        }
        // Update only editable fields. Telemetry and color stay intact; photos are changed explicitly below.
        await db.Vehicles.Where(v => v.Id == id).ExecuteUpdateAsync(s => s.SetProperty(v => v.Name, data.Name.Trim())
            .SetProperty(v => v.ItNo, data.ItNo).SetProperty(v => v.ModuleId, data.ModuleId).SetProperty(v => v.Vincode, data.Vincode)
            .SetProperty(v => v.LicenseNo, data.LicenseNo).SetProperty(v => v.AssembleYear, data.AssembleYear)
            .SetProperty(v => v.DriverFullname, data.DriverFullname).SetProperty(v => v.DriverPhone, data.DriverPhone)
            .SetProperty(v => v.DriverWorkTime, data.DriverWorkTime).SetProperty(v => v.BrandId, data.BrandId).SetProperty(v => v.TypeId, data.TypeId)
            .SetProperty(v => v.MotorcadeId, data.MotorcadeId).SetProperty(v => v.DeptId, data.DeptId).SetProperty(v => v.AreaId, data.AreaId)
            .SetProperty(v => v.Notes, data.Notes).SetProperty(v => v.ImageId, data.ImageId), ct);
        if (!groups.SequenceEqual(before.GroupIds))
        {
            await db.Database.ExecuteSqlAsync($"DELETE FROM public.vehicle_group_link WHERE vehicle_id = {id}", ct);
            foreach (var group in groups) await db.Database.ExecuteSqlAsync($"INSERT INTO public.vehicle_group_link (vehicle_id,group_id) VALUES ({id},{group})", ct);
        }
        if (input.Photo is not null) await ReplacePhoto(id, photo, ct);
        await transaction.CommitAsync(ct);
        return id;
    }
}
