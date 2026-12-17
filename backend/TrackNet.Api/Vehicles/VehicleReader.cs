using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using TrackNet.Data;
using TrackNet.Data.Entities;

namespace TrackNet.Api.Vehicles;

public sealed record VehicleRow(int Id, string Name, string? Module, string? Type, string? Brand,
    string? LicenseNo, string? Motorcade, string? Dept, string? Area, string? Vincode, string? DriverFullname, string? DriverPhone);
public sealed record VehicleOption(int Id, string Name, string?[]? SearchValues, string? DisplayName = null, string? LicenseNo = null);
public sealed record VehicleGroupRow(int Id, string Name);

public sealed class VehicleReader(TrackNetDbContext db)
{
    // The flag comes from the current database profile, never a client-supplied role or group id.
    private IQueryable<Principal> SystemUsers(int userId) => db.Principals.Where(p => p.Id == userId && p.Enabled && p.Group != null && p.Group.System);

    private IQueryable<int> KeyGroups(int actor) => db.Database.SqlQuery<int>($"""
        SELECT unnest(vehicle_group_ids) AS "Value" FROM public.tracknet_integration_key
        WHERE actor_id = {actor} AND revoked_at IS NULL AND expires_at > now()
        """);

    public IQueryable<VehicleGroup> VisibleGroups(int userId)
    {
        if (userId < 0)
        {
            var ids = KeyGroups(userId);
            return db.VehicleGroups.AsNoTracking().Where(g => ids.Contains(g.Id));
        }
        var system = SystemUsers(userId);
        return db.VehicleGroups.AsNoTracking().Where(g => system.Any() ||
            db.VehicleGroupVisibilities.Any(access => access.UserId == userId && access.VehicleGroupId == g.Id));
    }

    public IQueryable<Vehicle> VisibleVehicles(int userId)
    {
        if (userId < 0)
        {
            var ids = KeyGroups(userId);
            return db.Vehicles.AsNoTracking().Where(v => db.VehicleGroupLinks.Any(l => l.VehicleId == v.Id && ids.Contains(l.GroupId)));
        }
        var system = SystemUsers(userId);
        return db.Vehicles.AsNoTracking().Where(v => system.Any() ||
            db.VehicleVisibilities.Any(access => access.UserId == userId && access.VehicleId == v.Id) ||
            db.VehicleGroupLinks.Any(link => link.VehicleId == v.Id && db.VehicleGroupVisibilities.Any(access =>
                access.UserId == userId && access.VehicleGroupId == link.GroupId)));
    }

    private static readonly Expression<Func<Vehicle, VehicleRow>> Projection = v => new(v.Id, v.Name,
        v.Module == null ? null : v.Module.SerialNo, v.Type == null ? null : v.Type.Value,
        v.Brand == null ? null : v.Brand.Value, v.LicenseNo, v.Motorcade == null ? null : v.Motorcade.Value,
        v.Dept == null ? null : v.Dept.Value, v.Area == null ? null : v.Area.Value, v.Vincode, v.DriverFullname, v.DriverPhone);

    public static async Task<VehicleOption[]> Options(IQueryable<Vehicle> visible, bool includeSearch, CancellationToken ct)
    {
        var rows = visible.OrderBy(v => v.Name).ThenBy(v => v.Id);
        if (!includeSearch)
            return await rows.Select(v => new VehicleOption(v.Id, v.Name, null, null, null)).ToArrayAsync(ct);

        return (await rows.Select(Projection).ToArrayAsync(ct)).Select(v => new VehicleOption(v.Id, v.Name,
            [v.Name, v.Module, v.Vincode, v.LicenseNo, v.DriverFullname, v.DriverPhone,
             v.Brand, v.Type, v.Motorcade, v.Dept, v.Area])).ToArray();
    }

    public Task<VehicleRow[]> List(int userId, int? groupId, CancellationToken ct)
    {
        var vehicles = VisibleVehicles(userId);
        var groups = VisibleGroups(userId);
        if (groupId.HasValue)
            vehicles = vehicles.Where(v => groups.Any(g => g.Id == groupId.Value) &&
                db.VehicleGroupLinks.Any(link => link.VehicleId == v.Id && link.GroupId == groupId.Value));
        // EXISTS instead of joining access tables: duplicate links must not duplicate vehicles.
        return vehicles.OrderBy(v => v.Name).ThenBy(v => v.Id).Select(Projection).ToArrayAsync(ct);
    }

    public Task<VehicleRow?> Find(int userId, int id, CancellationToken ct) =>
        VisibleVehicles(userId).Where(v => v.Id == id).Select(Projection).SingleOrDefaultAsync(ct);

    public Task<VehicleGroupRow[]> Groups(int userId, CancellationToken ct) => VisibleGroups(userId)
        .OrderBy(g => g.Name).ThenBy(g => g.Id).Select(g => new VehicleGroupRow(g.Id, g.Name)).ToArrayAsync(ct);
}
