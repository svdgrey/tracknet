using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using NetTopologySuite.Geometries.Prepared;
using TrackNet.Api.Geozones;
using TrackNet.Api.Users;
using TrackNet.Api.Vehicles;
using TrackNet.Data;

namespace TrackNet.Api.Monitoring;

public sealed record HistoryZone(int Id, string Name, string Shapes);
public sealed record ZoneEvent(int ZoneId, string ZoneName, string Kind, DateTime Time, DateTime? PreviousTime, decimal Latitude, decimal Longitude);
public sealed record ZoneHistoryResult(int PointCount, int InvalidPointCount, int GapCount, int ZoneCount, int[] SkippedZoneIds, ZoneEvent[] Events);

public sealed class GeozoneHistoryReader(TrackNetDbContext db, VehicleReader visibility, PositionReader positions)
{
    public async Task<ZoneHistoryResult> ReadLegacyReport(int actor,int vehicle,string from,string to,HistoryZone[] zones,CancellationToken ct)
    {
        async Task Check(){if(!await visibility.VisibleVehicles(actor).AnyAsync(v=>v.Id==vehicle,ct))throw new ManagementException(404,"Транспорт не знайдено або він недоступний.");}
        await Check();var range=HistoryReader.Range(from,to);
        var page=await positions.ReadHistoryAsync(vehicle,range.From,range.Until,ct);
        if(page.HasMore)throw new ManagementException(422,"Забагато GPS-позицій. Скоротіть період.");
        var events=LegacyEvents(page.Points,zones,ct);await Check();
        return new(page.Points.Count,0,0,zones.Length,[],events);
    }
    public static ZoneEvent[] LegacyEvents(IReadOnlyList<PositionPoint> points,HistoryZone[] zones,CancellationToken ct=default)
    {
        if((long)points.Count*zones.Length>5_000_000)throw new ManagementException(422,"Скоротіть період або кількість геозон.");
        var geometry=new LegacyReportZones(zones);var events=new List<ZoneEvent>();
        foreach(var zone in zones){bool? previous=null;DateTime? previousTime=null;
            foreach(var point in points){
                ct.ThrowIfCancellationRequested();
                var inside=geometry.Contains(zone.Id,point.Latitude,point.Longitude);
                if(previous.HasValue&&inside!=previous){
                    if(events.Count>=20000)throw new ManagementException(422,"Забагато подій. Скоротіть період.");
                    events.Add(new(zone.Id,zone.Name,inside?"enter":"exit",point.Time,previousTime,point.Latitude??decimal.MinValue,point.Longitude??decimal.MinValue));
                }
                previous=inside;previousTime=point.Time;
            }
        }return events.ToArray();
    }
    public Task<ZoneHistoryResult> Read(int actor, int vehicle, string from, string to, int? zoneId, CancellationToken ct) =>
        ReadSelected(actor, vehicle, from, to, zoneId.HasValue ? [zoneId.Value] : null, ct);
    public async Task<ZoneHistoryResult> ReadSelected(int actor, int vehicle, string from, string to, int[]? zoneIds, CancellationToken ct)
    {
        async Task CheckVehicle() { if (!await visibility.VisibleVehicles(actor).AnyAsync(v => v.Id == vehicle, ct)) throw new ManagementException(404, "Транспорт не знайдено або він недоступний."); }
        await CheckVehicle();
        var range = HistoryReader.Range(from, to);
        var query = db.Geozones.AsNoTracking().Where(g => zoneIds == null || zoneIds.Contains(g.Id)).OrderBy(g => g.Id).Select(g => new HistoryZone(g.Id, g.Name, g.Shapes));
        var zones = await query.Take(201).ToArrayAsync(ct);
        if (zoneIds != null && zones.Length != zoneIds.Distinct().Count()) throw new ManagementException(404, "Геозону не знайдено.");
        if (zones.Length > 200) throw new ManagementException(422, "Забагато геозон. Оберіть одну геозону.");
        var page = await positions.ReadHistoryAsync(vehicle, range.From, range.Until, ct);
        var precedingFrom = range.From > DateTime.MinValue.AddMinutes(15) ? range.From.AddMinutes(-15) : DateTime.MinValue;
        var before = range.From > precedingFrom ? await positions.ReadAsync(vehicle, precedingFrom, range.From, 10000, ct) : new PositionPage([], false);
        if (page.HasMore || before.HasMore) throw new ManagementException(422, "Забагато GPS-позицій. Скоротіть період; неповна історія не відображається.");
        var result = Analyze(before.Points.Concat(page.Points).ToArray(), zones, range.From, range.Until, ct);
        await CheckVehicle();
        var currentZones = await query.Take(201).ToArrayAsync(ct);
        if (!zones.SequenceEqual(currentZones)) throw new ManagementException(409, "Геозони змінилися під час розрахунку. Повторіть запит.");
        return result;
    }
    public static ZoneHistoryResult Analyze(IReadOnlyList<PositionPoint> points, IReadOnlyList<HistoryZone> zones, DateTime from, DateTime until, CancellationToken ct = default)
    {
        if ((long)points.Count * zones.Count > 5_000_000) throw new ManagementException(422, "Скоротіть період або оберіть одну геозону.");
        var skipped = new List<int>();
        var prepared = new List<(HistoryZone Zone, IPreparedGeometry[] Areas)>();
        foreach (var zone in zones)
        {
            ct.ThrowIfCancellationRequested();
            try {
                var areas = GeozoneGeometry.Parse(zone.Shapes);
                if (areas.Length == 0) { skipped.Add(zone.Id); continue; }
                prepared.Add((zone, areas.Select(PreparedGeometryFactory.Prepare).ToArray()));
            } catch (ManagementException) { skipped.Add(zone.Id); }
        }
        var events = new List<ZoneEvent>(); var invalid = 0; var gaps = 0;
        var states = new bool[prepared.Count]; DateTime? previous = null; var firstInPeriod = true;
        foreach (var group in points.GroupBy(p => p.Time))
        {
            ct.ThrowIfCancellationRequested();
            var p = group.First(); if (p.Time >= until) break;
            var inPeriod = p.Time >= from;
            if (group.Count() != 1 || p.Latitude is null or < -90 or > 90 || p.Longitude is null or < -180 or > 180)
            { if (inPeriod) invalid += group.Count(); previous = null; continue; }
            if (previous.HasValue && (p.Time <= previous || p.Time - previous > TimeSpan.FromMinutes(15))) { if (inPeriod) gaps++; previous = null; }
            var point = new Point((double)p.Longitude.Value, (double)p.Latitude.Value);
            for (var i = 0; i < prepared.Count; i++)
            {
                var (zone, areas) = prepared[i];
                var inside = areas.Any(area => area.Covers(point)); // Boundary belongs to the zone; holes do not.
                if (inPeriod)
                {
                    string? kind = previous.HasValue && inside != states[i] ? (inside ? "enter" : "exit") :
                        inside && (!previous.HasValue || firstInPeriod) ? "observedInside" : null;
                    if (kind != null) {
                        if (events.Count >= 20000) throw new ManagementException(422, "Забагато подій. Скоротіть період або оберіть геозону.");
                        events.Add(new(zone.Id, zone.Name, kind, p.Time, kind == "observedInside" ? null : previous, p.Latitude.Value, p.Longitude.Value));
                    }
                }
                states[i] = inside;
            }
            if (inPeriod) firstInPeriod = false;
            previous = p.Time;
        }
        return new(points.Count(p => p.Time >= from && p.Time < until), invalid, gaps, prepared.Count, skipped.ToArray(), events.ToArray());
    }
}
