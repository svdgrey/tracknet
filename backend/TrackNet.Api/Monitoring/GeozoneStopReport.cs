using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using NetTopologySuite.Geometries.Prepared;
using TrackNet.Api.Geozones;
using TrackNet.Api.Users;
using TrackNet.Data;

namespace TrackNet.Api.Monitoring;

public sealed record ZoneStopRow(ReportVehicle Vehicle, ReportZone Zone, DateTime Begin, DateTime End, long DurationSeconds, decimal Latitude, decimal Longitude, bool OpenStart, bool OpenEnd);
public sealed record ZoneStopTotal(ReportVehicle Vehicle, ReportZone Zone, int Stops, long DurationSeconds);
public sealed record ZoneStopQuality(ReportVehicle Vehicle, int Points, int InvalidPoints, int Gaps);
public sealed record ZoneStopAnalysis(ZoneStopRow[] Rows, ZoneStopQuality Quality, int[] SkippedZoneIds);
public sealed record ZoneStopReportData(string From, string To, ReportZone[] Zones, ZoneStopRow[] Rows, ZoneStopTotal[] Totals, ZoneStopQuality[] Quality, int[] SkippedZoneIds);

public sealed class GeozoneStopReport(TrackNetDbContext db, PositionReader positions, GeozoneReport access)
{
    public const string Note = "Стоянка: швидкість ≤ 4 км/год та понад 5 хв поспіль усередині зони. Поточні межі; час — як у GPS. Пропуски понад 15 хв не з’єднуються. Зони, що перетинаються, враховуються окремо; сума не є унікальним часом стоянки.";
    public async Task<ZoneStopReportData> Read(int actor, string from, string to, int[] vehicleIds, int[] zoneIds, CancellationToken ct)
    {
        var range = HistoryReader.Range(from, to);
        var vehicles = await access.Vehicles(actor, vehicleIds).ToArrayAsync(ct);
        if (vehicles.Length != vehicleIds.Length) throw new ManagementException(404, "Транспорт не знайдено або він недоступний.");
        var zoneQuery = db.Geozones.AsNoTracking().Where(z => zoneIds.Contains(z.Id)).OrderBy(z => z.Id).Select(z => new HistoryZone(z.Id,z.Name,z.Shapes));
        var zones = await zoneQuery.ToArrayAsync(ct);
        if (zones.Length != zoneIds.Length) throw new ManagementException(404, "Геозону не знайдено.");
        var rows = new List<ZoneStopRow>(); var quality = new List<ZoneStopQuality>(); var skipped = new HashSet<int>(); long count = 0;
        foreach (var vehicle in vehicles)
        {
            var page = await positions.ReadHistoryAsync(vehicle.Id, range.From, range.Until, ct); count += page.Points.Count;
            if (page.HasMore || count > 250000 || count * zones.Length > 5_000_000) throw TooLarge();
            var result = Analyze(vehicle,page.Points,zones,ct);
            if (rows.Count + result.Rows.Length > 20000) throw TooLarge();
            rows.AddRange(result.Rows); quality.Add(result.Quality); skipped.UnionWith(result.SkippedZoneIds);
        }
        var currentZones = await zoneQuery.ToArrayAsync(ct);
        if (!zones.SequenceEqual(currentZones)) throw new ManagementException(409,"Геозони змінилися. Сформуйте звіт повторно.");
        await access.VerifyVehicles(actor,vehicles,ct);
        var grouped = rows.ToLookup(r => (r.Vehicle.Id,r.Zone.Id));
        var totals = vehicles.SelectMany(v => zones.Where(z => !skipped.Contains(z.Id)).Select(z => {
            var selected = grouped[(v.Id,z.Id)].ToArray();
            return new ZoneStopTotal(v,new(z.Id,z.Name),selected.Length,selected.Sum(r => r.DurationSeconds));
        })).ToArray();
        return new(from,to,zones.Select(z => new ReportZone(z.Id,z.Name)).ToArray(),rows.OrderBy(r => r.Begin).ThenBy(r => r.Zone.Id).ThenBy(r => r.Vehicle.Id).ToArray(),totals,quality.ToArray(),skipped.Order().ToArray());
    }
    private static ManagementException TooLarge() => new(422,"Звіт завеликий. Скоротіть період або кількість транспорту / геозон.");
    public static ZoneStopAnalysis Analyze(ReportVehicle vehicle, IReadOnlyList<PositionPoint> points, IReadOnlyList<HistoryZone> zones, CancellationToken ct = default)
    {
        if ((long)points.Count * zones.Count > 5_000_000) throw TooLarge();
        // All equal-time samples are ambiguous, including the first: do not choose an arbitrary location.
        var duplicates = points.GroupBy(p => p.Time).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        var data = HistoryReader.Analyze(points.Select(p => duplicates.Contains(p.Time) ? p with { Latitude = null } : p).ToArray());
        var rows = new List<ZoneStopRow>(); var skipped = new List<int>();
        foreach (var zone in zones)
        {
            ct.ThrowIfCancellationRequested(); IPreparedGeometry[] areas;
            try { areas = GeozoneGeometry.Parse(zone.Shapes).Select(PreparedGeometryFactory.Prepare).ToArray(); }
            catch (ManagementException) { skipped.Add(zone.Id); continue; }
            if (areas.Length == 0) { skipped.Add(zone.Id); continue; }
            foreach (var track in data.Tracks)
            {
                var inside = new bool[track.Length];
                for (var i = 0; i < track.Length; i++) { ct.ThrowIfCancellationRequested(); var p = track[i]; inside[i] = areas.Any(a => a.Covers(new Point((double)p.Longitude,(double)p.Latitude))); }
                var index = 0;
                while (index < track.Length)
                {
                    if (!inside[index] || track[index].Speed > 4) { index++; continue; }
                    var start = index;
                    while (index + 1 < track.Length && inside[index + 1] && track[index + 1].Speed <= 4) index++;
                    var observedEnd = index + 1 < track.Length && inside[index + 1] && track[index + 1].Speed > 4;
                    var end = observedEnd ? index + 1 : index;
                    var seconds = (long)(track[end].Time-track[start].Time).TotalSeconds;
                    if (seconds > 300)
                    {
                        if (rows.Count >= 20000) throw TooLarge();
                        rows.Add(new(vehicle,new(zone.Id,zone.Name),track[start].Time,track[end].Time,seconds,track[start].Latitude,track[start].Longitude,
                            start == 0 || track[start-1].Speed <= 4 || !inside[start-1],!observedEnd));
                    }
                    index++;
                }
            }
        }
        return new(rows.ToArray(),new(vehicle,data.PointCount,data.InvalidPointCount,data.GapCount),skipped.ToArray());
    }
    public static string Bounds(ZoneStopRow row) => row.OpenStart && row.OpenEnd ? "Початок і кінець невідомі" : row.OpenStart ? "Початок невідомий" : row.OpenEnd ? "Кінець невідомий" : "За GPS-точками";
    public static byte[] Excel(ZoneStopReportData report, CancellationToken ct = default)
    {
        using var book = new XLWorkbook(); var sheet = book.AddWorksheet("Стоянки в геозонах"); Setup(sheet,10,report);
        string[] headers = ["Геозона","Транспорт","Держ. номер","Марка / тип","Автоколона","Початок (GPS)","Кінець (GPS)","Тривалість","Координати початку","Межі спостереження"];
        for (var c=0;c<headers.Length;c++) sheet.Cell(6,c+1).Value=headers[c];
        var row=7;
        foreach(var item in report.Rows)
        {
            ct.ThrowIfCancellationRequested(); var v=item.Vehicle;
            sheet.Cell(row,1).Value=item.Zone.Name; sheet.Cell(row,2).Value=v.Name; sheet.Cell(row,3).Value=v.LicenseNo ?? "";
            sheet.Cell(row,4).Value=string.Join(" / ",new[]{v.Brand,v.Type}.Where(s=>!string.IsNullOrEmpty(s))); sheet.Cell(row,5).Value=v.Motorcade ?? "";
            GeozoneReport.SetTime(sheet.Cell(row,6),item.Begin); GeozoneReport.SetTime(sheet.Cell(row,7),item.End);
            Duration(sheet.Cell(row,8),item.DurationSeconds); sheet.Cell(row,9).Value=FormattableString.Invariant($"{item.Latitude}, {item.Longitude}"); sheet.Cell(row,10).Value=Bounds(item); row++;
        }
        GeozoneReport.Finish(sheet,10,row-1);
        var summary=book.AddWorksheet("Підсумки"); Setup(summary,5,report);
        string[] titles=["Геозона","Транспорт","Держ. номер","Стоянки","Тривалість"];
        for(var c=0;c<titles.Length;c++) summary.Cell(6,c+1).Value=titles[c];
        row=7;
        foreach(var t in report.Totals)
        {
            ct.ThrowIfCancellationRequested(); summary.Cell(row,1).Value=t.Zone.Name; summary.Cell(row,2).Value=t.Vehicle.Name; summary.Cell(row,3).Value=t.Vehicle.LicenseNo ?? "";
            summary.Cell(row,4).Value=t.Stops; Duration(summary.Cell(row,5),t.DurationSeconds); row++;
        }
        GeozoneReport.Finish(summary,5,row-1);
        if (report.Totals.Length>0) {
            summary.Cell(row,1).Value="Сума по зонах"; summary.Cell(row,4).Value=report.Totals.Sum(t=>t.Stops); Duration(summary.Cell(row,5),report.Totals.Sum(t=>t.DurationSeconds));
            summary.Row(row).Style.Font.Bold=true; summary.PageSetup.PrintAreas.Clear(); summary.PageSetup.PrintAreas.Add(1,1,row,5);
        }
        var quality=book.AddWorksheet("Якість GPS"); Setup(quality,5,report);
        string[] qualityHeaders=["Транспорт","Держ. номер","GPS-позиції","Некоректні позиції","Розриви GPS"];
        for(var c=0;c<qualityHeaders.Length;c++) quality.Cell(6,c+1).Value=qualityHeaders[c];
        row=7;
        foreach(var q in report.Quality) { ct.ThrowIfCancellationRequested(); quality.Cell(row,1).Value=q.Vehicle.Name; quality.Cell(row,2).Value=q.Vehicle.LicenseNo ?? ""; quality.Cell(row,3).Value=q.Points; quality.Cell(row,4).Value=q.InvalidPoints; quality.Cell(row,5).Value=q.Gaps; row++; }
        GeozoneReport.Finish(quality,5,row-1);
        using var stream=new MemoryStream(); ct.ThrowIfCancellationRequested(); book.SaveAs(stream); ct.ThrowIfCancellationRequested(); return stream.ToArray();
    }
    private static void Duration(IXLCell cell,long seconds) { cell.Value=seconds/86400d; cell.Style.NumberFormat.Format="[h]:mm:ss"; }
    private static void Setup(IXLWorksheet sheet,int columns,ZoneStopReportData report)
    {
        sheet.Style.Font.FontName="Calibri"; sheet.Style.Font.FontSize=11; sheet.Columns(1,columns).Width=columns==5?30:22;
        sheet.Range(1,1,1,columns).Merge().Value="Звіт по стоянках у геозонах"; sheet.Row(1).Style.Font.Bold=true; sheet.Row(1).Style.Font.FontSize=18; sheet.Row(1).Height=30;
        sheet.Range(2,1,2,columns).Merge().Value=$"Період: {report.From} — {report.To} (включно)";
        sheet.Range(3,1,3,columns).Merge().Value=Note;
        sheet.Range(4,1,4,columns).Merge().Value="Геозони: "+string.Join(", ",report.Zones.Select(z=>z.Name));
        sheet.Range(5,1,5,columns).Merge().Value=$"Стоянки по зонах: {report.Rows.Length} · Пропущені геозони: {string.Join(", ",report.SkippedZoneIds)} · Некоректні GPS: {report.Quality.Sum(q=>q.InvalidPoints)} · Розриви: {report.Quality.Sum(q=>q.Gaps)}";
        sheet.Rows(3,5).Style.Alignment.WrapText=true; sheet.Row(3).Height=60; sheet.Row(4).Height=45; sheet.Row(5).Height=40;
        sheet.SheetView.FreezeRows(6); sheet.PageSetup.PaperSize=XLPaperSize.A4Paper; sheet.PageSetup.PageOrientation=XLPageOrientation.Landscape;
        sheet.PageSetup.FitToPages(1,0); sheet.PageSetup.SetRowsToRepeatAtTop(1,6); sheet.PageSetup.Margins.Left=.25; sheet.PageSetup.Margins.Right=.25;
        sheet.PageSetup.Footer.Center.AddText(XLHFPredefinedText.PageNumber);
    }
}
