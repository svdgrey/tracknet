using Microsoft.EntityFrameworkCore;
using TrackNet.Api.Vehicles;
using TrackNet.Data;
using TrackNet.Api.Geozones;
using TrackNet.Api.Users;

namespace TrackNet.Api.Monitoring;

public sealed class MonitoringReader(TrackNetDbContext db, VehicleReader visibility)
{
    public async Task<object> Read(int actor, CancellationToken ct)
    {
        var visible = visibility.VisibleVehicles(actor);
        var groups = await visibility.Groups(actor, ct);
        var groupIds = groups.Select(g => g.Id).ToArray();
        var rows = await visible.OrderBy(v => v.Name).ThenBy(v => v.Id).Select(v => new {
            v.Id, v.Name, v.LicenseNo, v.Latitude, v.Longitude, v.Direction, v.Speed, v.LatestPosTime, v.ImageId,
            moduleState = v.Module == null ? (bool?)null : v.Module.State,
            moduleUpdateTime = v.Module == null ? null : v.Module.UpdateTime
        }).ToArrayAsync(ct);
        var links = await db.VehicleGroupLinks.Where(l => groupIds.Contains(l.GroupId) && visible.Any(v => v.Id == l.VehicleId))
            .Select(l => new { l.VehicleId, l.GroupId }).Distinct().ToArrayAsync(ct);
        var zones = await db.Geozones.AsNoTracking().OrderBy(g => g.Name).ThenBy(g => g.Id)
            .Select(g => new { g.Id, g.Name, g.Shapes }).ToArrayAsync(ct);
        var geozones = zones.Select(g => {
            string? shapes = g.Shapes;
            try { GeozoneGeometry.Validate(shapes); }
            catch (ManagementException) { shapes = null; }
            return new { g.Id, g.Name, shapes };
        }).ToArray();
        return new { vehicles = rows, groups, memberships = links, geozones };
    }
}
