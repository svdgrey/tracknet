using System.Text;
using Microsoft.EntityFrameworkCore;
using TrackNet.Api.Users;
using TrackNet.Data.Entities;

namespace TrackNet.Api.Vehicles;

public sealed partial class VehicleEditor
{
    private const string PhotoPrefix = "tracknet-photo:";
    private async Task ReplacePhoto(int id, byte[]? photo, CancellationToken ct)
    {
        var previous = await db.Vehicles.Where(v => v.Id == id).Select(v => v.ImageViewId).SingleAsync(ct);
        int? next = null;
        if (photo is not null)
        {
            var image = new Image { Name = PhotoPrefix + Guid.NewGuid().ToString("N"),
                Image1 = Encoding.UTF8.GetBytes("data:image/png;base64," + Convert.ToBase64String(photo)) };
            db.Images.Add(image); await db.SaveChangesAsync(ct); next = image.Id;
        }
        await db.Vehicles.Where(v => v.Id == id).ExecuteUpdateAsync(s => s.SetProperty(v => v.ImageViewId, next), ct);
        await CleanPhoto(previous, ct);
    }
    private Task<int> CleanPhoto(int? id, CancellationToken ct) => db.Images.Where(i => i.Id == id && i.Name.StartsWith(PhotoPrefix) &&
        !db.Vehicles.Any(v => v.ImageViewId == i.Id)).ExecuteDeleteAsync(ct);

    public async Task<(byte[] Bytes, string ContentType)?> ReadPhoto(int actor, int id, CancellationToken ct)
    {
        var vehicle = await reader.VisibleVehicles(actor).Where(v => v.Id == id).Select(v => new { v.ImageViewId }).SingleOrDefaultAsync(ct) ?? throw Missing();
        if (vehicle.ImageViewId is null) return null;
        var image = await db.Images.Where(i => i.Id == vehicle.ImageViewId).Select(i => i.Image1).SingleOrDefaultAsync(ct);
        return image is null ? null : VehiclePhotoCodec.ReadLegacy(image);
    }
    private async Task<object> GroupSnapshot(int id, string name, CancellationToken ct) => new
    {
        name,
        vehicles = await db.VehicleGroupLinks.Where(l => l.GroupId == id).Select(l => l.VehicleId).Distinct().Order().ToArrayAsync(ct),
        users = await db.VehicleGroupVisibilities.Where(l => l.VehicleGroupId == id).Select(l => l.UserId).Distinct().Order().ToArrayAsync(ct)
    };
    private async Task EnsureAllMembershipsVisible(int actor, VehicleFields fields, CancellationToken ct)
    {
        if (await IsSystem(actor, ct)) return;
        var visible = await reader.VisibleGroups(actor).Select(g => g.Id).ToArrayAsync(ct);
        if (fields.GroupIds.Except(visible).Any()) throw new ManagementException(403, "Недостатньо прав для видалення цього транспорту.");
    }
    public async Task<object> Deletion(int actor, int id, bool group, CancellationToken ct)
    {
        if (group)
        {
            var row = await reader.VisibleGroups(actor).SingleOrDefaultAsync(g => g.Id == id, ct) ?? throw Missing();
            return new { row.Name, version = Version(actor, "delete-group", id, await GroupSnapshot(id, row.Name, ct)) };
        }
        var fields = await Fields(actor, id, ct);
        await EnsureAllMembershipsVisible(actor, fields, ct);
        return new { fields.Name, version = Version(actor, "delete-vehicle", id, await Snapshot(id, fields, ct)) };
    }
    public async Task Delete(int actor, int id, bool group, string version, CancellationToken ct)
    {
        await Deletion(actor, id, group, ct); // Authorize before locking any row.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (group)
        {
            await db.Database.ExecuteSqlAsync($"SELECT id FROM public.vehicle_group WHERE id = {id} FOR UPDATE", ct);
            var row = await reader.VisibleGroups(actor).SingleOrDefaultAsync(g => g.Id == id, ct) ?? throw Missing();
            CheckVersion(actor, "delete-group", id, await GroupSnapshot(id, row.Name, ct), version);
            await db.Database.ExecuteSqlAsync($"DELETE FROM public.vehicle_group_link WHERE group_id = {id}", ct);
            await db.Database.ExecuteSqlAsync($"DELETE FROM public.vehicle_group_visibility WHERE vehicle_group_id = {id}", ct);
            await db.Database.ExecuteSqlAsync($"""
                UPDATE public.tracknet_integration_key SET vehicle_group_ids = array_remove(vehicle_group_ids, {id}),
                    revision = revision + 1 WHERE {id} = ANY(vehicle_group_ids)
                """, ct);
            await db.VehicleGroups.Where(g => g.Id == id).ExecuteDeleteAsync(ct);
        }
        else
        {
            await db.Database.ExecuteSqlAsync($"SELECT id FROM public.vehicle WHERE id = {id} FOR UPDATE", ct);
            var fields = await Fields(actor, id, ct);
            await EnsureAllMembershipsVisible(actor, fields, ct);
            CheckVersion(actor, "delete-vehicle", id, await Snapshot(id, fields, ct), version);
            var photoId = await db.Vehicles.Where(v => v.Id == id).Select(v => v.ImageViewId).SingleAsync(ct);
            await db.Database.ExecuteSqlAsync($"DELETE FROM public.vehicle_group_link WHERE vehicle_id = {id}", ct);
            await db.Database.ExecuteSqlAsync($"DELETE FROM public.vehicle_visibility WHERE vehicle_id = {id}", ct);
            // vehicle INHERITS mobile. Never delete the parent mobile row or the position hierarchy.
            await db.Database.ExecuteSqlAsync($"DELETE FROM ONLY public.vehicle WHERE id = {id}", ct);
            await CleanPhoto(photoId, ct);
        }
        await transaction.CommitAsync(ct);
    }
}
