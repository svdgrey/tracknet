using Microsoft.EntityFrameworkCore;
using TrackNet.Api.Vehicles;
using TrackNet.Data;
using TrackNet.Api.Geozones;
using TrackNet.Api.Users;

namespace TrackNet.Api.Monitoring;

public sealed class MonitoringReader(TrackNetDbContext db, VehicleReader visibility, TrackNet.Api.Modules.ModuleConnections? connections = null)
{
    public async Task<object> Read(int actor, CancellationToken ct, UserRights? access = null)
    {
        var online = connections == null ? [] : await connections.Read(ct);
        var visible = visibility.VisibleVehicles(actor);
        var pattern = await db.Principals.Where(p => p.Id == actor && p.Enabled)
            .Select(p => p.Group == null ? null : p.Group.VehiclePattern).SingleOrDefaultAsync(ct);
        var groups = await visibility.Groups(actor, ct);
        var groupIds = groups.Select(g => g.Id).ToArray();
        var rows = await visible.OrderBy(v => v.Name).ThenBy(v => v.Id).Select(v => new {
            v.Id, v.Name, v.LicenseNo, v.Latitude, v.Longitude, v.Direction, v.Speed, v.LatestPosTime, v.ImageId, v.ImageViewId,
            v.ModuleId,
            moduleUpdateTime = v.Module == null ? null : v.Module.UpdateTime,
            labelValues = new string?[] { v.Name, v.Module == null ? null : v.Module.SerialNo, v.AssembleYear, v.Vincode,
                v.LicenseNo, v.DriverFullname, v.DriverPhone, v.Brand == null ? null : v.Brand.Value,
                v.Type == null ? null : v.Type.Value, v.Dept == null ? null : v.Dept.Value,
                v.Area == null ? null : v.Area.Value, v.Color == null ? null : v.Color.Value, v.Motorcade == null ? null : v.Motorcade.Value }
        }).ToArrayAsync(ct);
        var links = await db.VehicleGroupLinks.Where(l => groupIds.Contains(l.GroupId) && visible.Any(v => v.Id == l.VehicleId))
            .Select(l => new { l.VehicleId, l.GroupId }).Distinct().ToArrayAsync(ct);
        var zones = access?.Geozones.View == false ? [] : await db.Geozones.AsNoTracking().OrderBy(g => g.Name).ThenBy(g => g.Id)
            .Select(g => new { g.Id, g.Name, g.Shapes }).ToArrayAsync(ct);
        var geozones = zones.Select(g => {
            string? shapes = g.Shapes;
            try { GeozoneGeometry.Validate(shapes); }
            catch (ManagementException) { shapes = null; }
            return new { g.Id, g.Name, shapes };
        }).ToArray();
        if (access?.Modules.View == false)
            foreach (var row in rows) row.labelValues[1] = null;
        var vehicles = rows.Select(v => new { v.Id, v.Name, v.LicenseNo, v.Latitude, v.Longitude, v.Direction,
            v.Speed, v.LatestPosTime, v.ImageId, v.ImageViewId, moduleState = v.ModuleId.HasValue ? (bool?)online.Contains(v.ModuleId.Value) : null, v.moduleUpdateTime,
            searchValues = new[] { v.labelValues[0], v.labelValues[1], v.labelValues[3], v.labelValues[4], v.labelValues[5], v.labelValues[6], v.labelValues[7], v.labelValues[8], v.labelValues[9], v.labelValues[10], v.labelValues[12] },
            displayName = VehicleTreeLabel.Format(pattern, v.labelValues) }).ToArray();
        return new { vehicles, groups, memberships = links, geozones };
    }
}
