using Microsoft.EntityFrameworkCore;
using TrackNet.Api.Vehicles;
using TrackNet.Data;
using TrackNet.Api.Geozones;
using TrackNet.Api.Users;

namespace TrackNet.Api.Monitoring;

public sealed record AntiSpoofStatus(DateTime StartedAt, long RejectedCount);

public sealed class MonitoringReader(TrackNetDbContext db, VehicleReader visibility, TrackNet.Api.Modules.ModuleConnections? connections = null)
{
    private sealed record RejectionSeries(int VehicleId, DateTime StartedAt, long RejectedCount);

    public static async Task<Dictionary<int, AntiSpoofStatus>> ActiveAntiSpoof(
        TrackNetDbContext db, int[] visibleIds, CancellationToken ct)
    {
        if (visibleIds.Length == 0) return [];
        // Same boundary as PostgresGpsStore.BeginScreening. The first accepted
        // position advances latest_pos_time, excluding the entire previous episode.
        var active = await db.Database.SqlQuery<RejectionSeries>($"""
            SELECT v.id AS "VehicleId", min(io.time) AS "StartedAt", count(*) AS "RejectedCount"
            FROM public.vehicle v
            JOIN public.tracknet_gps_io io ON io.mobile_id = v.id AND io.time > v.latest_pos_time
            WHERE v.id = ANY({visibleIds}) AND v.module_id IS NOT NULL
              AND io.source = 'gps-antispoof'
              AND io.payload->>'Decision' IN ('Jump','Impossible','Recovering')
            GROUP BY v.id
            """).ToListAsync(ct);
        return active.ToDictionary(x => x.VehicleId, x => new AntiSpoofStatus(x.StartedAt, x.RejectedCount));
    }

    public async Task<object> Read(int actor, CancellationToken ct, UserRights? access = null)
    {
        var online = connections == null ? [] : await connections.ReadDetails(ct);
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
        var alerts = await ActiveAntiSpoof(db, rows.Where(v => v.ModuleId.HasValue &&
            v.LatestPosTime.HasValue && v.Speed == null &&
            online.TryGetValue(v.ModuleId.Value, out var issue) &&
            (issue == null || (issue.Code == "invalid" && issue.Reasons.Contains("anti-spoof"))))
            .Select(v => v.Id).ToArray(), ct);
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
            v.Speed, v.LatestPosTime, v.ImageId, v.ImageViewId, moduleState = v.ModuleId.HasValue ? (bool?)online.ContainsKey(v.ModuleId.Value) : null, v.moduleUpdateTime,
            gpsIssue = v.ModuleId.HasValue ? online.GetValueOrDefault(v.ModuleId.Value) : null,
            antiSpoof = alerts.GetValueOrDefault(v.Id),
            searchValues = VehicleTreeLabel.SearchValues(v.labelValues),
            displayName = VehicleTreeLabel.Format(pattern, v.labelValues) }).ToArray();
        return new { vehicles, groups, memberships = links, geozones };
    }
}
