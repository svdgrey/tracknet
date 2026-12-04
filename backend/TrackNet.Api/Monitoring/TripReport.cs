using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using TrackNet.Api.Users;

namespace TrackNet.Api.Monitoring;

public sealed record TripReportRow(ReportVehicle Vehicle, string Kind, DateTime Begin, DateTime End, long DurationSeconds, long DistanceMeters, decimal Latitude, decimal Longitude, bool OpenStart, bool OpenEnd, string? Location = null, string? City = null, string? Road = null, string? HouseNumber = null, int? AverageSpeed = null);
public sealed record TripReportTotal(ReportVehicle Vehicle, int Trips, int Stops, long TripSeconds, long StopSeconds, long DistanceMeters, int Points, int InvalidPoints, int Gaps, double? AverageSpeed = null, int? MaxSpeed = null, long? FullTripSeconds = null);
public sealed record TripReportData(string From, string To, TripReportRow[] Rows, TripReportTotal[] Totals, string View = "combined", TripSummaryRow[]? Summary = null);

public sealed class TripReport(HistoryReader history, GeozoneReport access, TrackNet.Api.SavedRoutes.NominatimClient geocoder)
{
    public const string Note = "Рух > 4 км/год, початок поїздки — від 60 с; стоянка — понад 5 хв. Короткі зупинки входять у поїздку. Час — як у GPS. Пропуски понад 15 хв не є стоянками. Межі позначені за наявними GPS-спостереженнями.";
    public async Task<TripReportData> Read(int actor,string from,string to,int[] ids,CancellationToken ct,string view="combined")
    {
        var range=HistoryReader.Range(from,to);
        if(view is not ("combined" or "stops" or "daily" or "summary"))throw new ManagementException(400,"Невідомий вид звіту.");
        if(view=="daily"&&from!=to)throw new ManagementException(400,"Для добового звіту оберіть один день.");
        var vehicles=await access.Vehicles(actor,ids).ToArrayAsync(ct);
        if(vehicles.Length!=ids.Length)throw new ManagementException(404,"Транспорт не знайдено або він недоступний.");
        var zones=view=="summary"?await access.AllZones(ct):null;
        var addresses=new LegacyReportAddresses(geocoder,zones==null?null:new LegacyReportZones(zones));
        var rows=new List<TripReportRow>();var totals=new List<TripReportTotal>();var summary=new List<TripSummaryRow>();long count=0;
        foreach(var vehicle in vehicles){
            ct.ThrowIfCancellationRequested();
            var window=range;
            if(view=="daily"){var work=LegacyTripAlgorithms.WorkWindow(range.From,vehicle.WorkTime);window=(work.From,work.Through.AddTicks(10));}
            var raw=window.Until>window.From?await history.ReadRawWindow(actor,vehicle.Id,window.From,window.Until,ct):[];
            count+=raw.Count;
            if(count>250000)throw new ManagementException(422,"Звіт завеликий. Скоротіть період або кількість транспорту.");
            if(view is "daily" or "summary"){
                var item=LegacyTripAlgorithms.Summary(vehicle,raw,window.From,window.Until,view=="daily");
                if(view=="daily"){
                    var begin=await addresses.Parts(item.BeginLatitude,item.BeginLongitude,ct);var end=await addresses.Parts(item.EndLatitude,item.EndLongitude,ct);
                    item=item with {BeginCity=begin?.City,BeginRoad=begin?.Road,BeginHouse=begin?.HouseNumber,EndCity=end?.City,EndRoad=end?.Road,EndHouse=end?.HouseNumber};
                }else item=item with {BeginLocation=await addresses.Resolve(item.BeginLatitude,item.BeginLongitude,ct),EndLocation=await addresses.Resolve(item.EndLatitude,item.EndLongitude,ct)};
                summary.Add(item);
                totals.Add(new(vehicle,0,0,0,0,item.DistanceMeters,raw.Count,0,0));continue;
            }
            var legacy=LegacyStopReport.Analyze(vehicle,raw);totals.Add(legacy.Total);
            var items=view=="stops"?legacy.Rows:LegacyTripAlgorithms.Events(vehicle,raw,range.From);
            if(rows.Count+items.Length>20000)throw new ManagementException(422,"Звіт завеликий. Скоротіть період або кількість транспорту.");
            foreach(var item in items){
                var address=item.Kind=="stop"?await addresses.Parts(item.Latitude,item.Longitude,ct):null;
                rows.Add(item with {City=address?.City,Road=address?.Road,HouseNumber=address?.HouseNumber});
            }
        }
        if(zones!=null)await access.VerifyZones(zones,ct);
        await access.VerifyVehicles(actor,vehicles,ct);
        return new(from,to,rows.ToArray(),totals.ToArray(),view,summary.ToArray());
    }
    public static TripReportRow[] Analyze(ReportVehicle vehicle, HistoryResult data)
    {
        var rows = new List<TripReportRow>();
        var blockStarts = data.Tracks.Select(t => t[0].Time).ToHashSet();
        foreach (var trip in data.Trips)
        {
            var p = trip.Points[0];
            rows.Add(new(vehicle, "trip", trip.Begin, trip.End, trip.DurationSeconds, trip.DistanceMeters, p.Latitude, p.Longitude,
                blockStarts.Contains(trip.Begin), !trip.EndedWithStop));
        }
        foreach (var track in data.Tracks)
        {
            var i = 0;
            while (i < track.Length)
            {
                if (track[i].Speed > 4) { i++; continue; }
                var start = i;
                while (i + 1 < track.Length && track[i + 1].Speed <= 4) i++;
                var end = i + 1 < track.Length ? i + 1 : i;
                var duration = (long)(track[end].Time - track[start].Time).TotalSeconds;
                if (duration > 300) rows.Add(new(vehicle, "stop", track[start].Time, track[end].Time, duration, 0, track[start].Latitude, track[start].Longitude, start == 0, end == track.Length - 1 && track[end].Speed <= 4));
                i++;
            }
        }
        return rows.ToArray();
    }
    public static byte[] Excel(TripReportData report, CancellationToken ct = default)
    {
        if(report.View=="stops")return LegacyStopReport.Excel(report,ct); return LegacyReportExports.Trips(report,ct);
    }
    public static string Title(string view) => view switch { "daily" => "Добовий звіт по транспорту", "summary" => "Зведений звіт по транспорту", "stops" => "Звіт по зупинкам", _ => "Звіт по поїздках і стоянках" };
    public static string Bounds(TripReportRow row) => row.OpenStart && row.OpenEnd ? "Початок і кінець невідомі" : row.OpenStart ? "Початок невідомий" : row.OpenEnd ? "Кінець невідомий" : "За GPS-точками";
    private static void Duration(IXLCell cell, long seconds) { cell.Value = seconds / 86400d; cell.Style.NumberFormat.Format = "[h]:mm:ss"; }
    private static void Setup(IXLWorksheet sheet, int columns, TripReportData report)
    {
        sheet.Style.Font.FontName = "Calibri"; sheet.Style.Font.FontSize = 11; sheet.Columns(1, columns).Width = 22;
        sheet.Range(1, 1, 1, columns).Merge().Value = Title(report.View); sheet.Row(1).Height = 30; sheet.Row(1).Style.Font.Bold = true; sheet.Row(1).Style.Font.FontSize = 18;
        sheet.Range(2, 1, 2, columns).Merge().Value = $"Період: {report.From} — {report.To} (включно)";
        sheet.Range(3, 1, 3, columns).Merge().Value = Note;
        sheet.Range(4, 1, 4, columns).Merge().Value = "Тривалість — лише за наявними GPS-точками. Невідомі межі не продовжуються до початку або кінця дня. Короткий рух може не утворити поїздку. Адреси поточні; якщо недоступні — координати. Середня швидкість — за GPS-точками, включно з нульовими.";
        sheet.Range(5, 1, 5, columns).Merge().Value = $"Поїздки: {report.Totals.Sum(t => t.Trips)} · Стоянки: {report.Totals.Sum(t => t.Stops)} · Некоректні позиції: {report.Totals.Sum(t => t.InvalidPoints)} · Розриви: {report.Totals.Sum(t => t.Gaps)}";
        sheet.Rows(3, 5).Style.Alignment.WrapText = true; sheet.Rows(3, 4).Height = 42; sheet.Row(5).Height = 30;
        sheet.SheetView.FreezeRows(6); sheet.PageSetup.PaperSize = XLPaperSize.A4Paper; sheet.PageSetup.PageOrientation = XLPageOrientation.Landscape;
        sheet.PageSetup.FitToPages(1, 0); sheet.PageSetup.SetRowsToRepeatAtTop(1, 6); sheet.PageSetup.Margins.Left = .25; sheet.PageSetup.Margins.Right = .25;
        sheet.PageSetup.Footer.Center.AddText(XLHFPredefinedText.PageNumber);
    }
}
