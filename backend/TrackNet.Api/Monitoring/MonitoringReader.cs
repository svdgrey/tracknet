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
        var pattern = await VehicleTreeLabel.Pattern(db, actor, ct);
        var groups = await visibility.Groups(actor, ct);
        var groupIds = groups.Select(g => g.Id).ToArray();
        var rows = await VehicleTreeLabel.Rows(visible, access?.Modules.View != false).Select(row => new {
            row.Vehicle.Id, row.Vehicle.Name, row.Vehicle.LicenseNo, row.Vehicle.Latitude, row.Vehicle.Longitude,
            row.Vehicle.Direction, row.Vehicle.Speed, row.Vehicle.LatestPosTime, row.Vehicle.ImageId, row.Vehicle.ImageViewId,
            row.Vehicle.ModuleId, moduleUpdateTime = row.Vehicle.Module == null ? null : row.Vehicle.Module.UpdateTime,
            labelValues = row.Values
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
        var vehicles = rows.Select(v => new { v.Id, v.Name, v.LicenseNo, v.Latitude, v.Longitude, v.Direction,
            v.Speed, v.LatestPosTime, v.ImageId, v.ImageViewId, moduleState = v.ModuleId.HasValue ? (bool?)online.Contains(v.ModuleId.Value) : null, v.moduleUpdateTime,
            searchValues = VehicleTreeLabel.SearchValues(v.labelValues),
            displayName = VehicleTreeLabel.Format(pattern, v.labelValues) }).ToArray();
        return new { vehicles, groups, memberships = links, geozones };
    }
}
