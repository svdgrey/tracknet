using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using TrackNet.Api.Users;

namespace TrackNet.Api.Monitoring;

public sealed record TripReportRow(ReportVehicle Vehicle, string Kind, DateTime Begin, DateTime End, long DurationSeconds, long DistanceMeters, decimal Latitude, decimal Longitude, bool OpenStart, bool OpenEnd, string? Location = null);
public sealed record TripReportTotal(ReportVehicle Vehicle, int Trips, int Stops, long TripSeconds, long StopSeconds, long DistanceMeters, int Points, int InvalidPoints, int Gaps, double? AverageSpeed = null, int? MaxSpeed = null);
public sealed record TripReportData(string From, string To, TripReportRow[] Rows, TripReportTotal[] Totals, string View = "combined", TripSummaryRow[]? Summary = null);

public sealed class TripReport(HistoryReader history, GeozoneReport access, TrackNet.Api.SavedRoutes.NominatimClient geocoder)
{
    public const string Note = "Рух > 4 км/год, початок поїздки — від 60 с; стоянка — понад 5 хв. Короткі зупинки входять у поїздку. Час — як у GPS. Пропуски понад 15 хв не є стоянками. Межі позначені за наявними GPS-спостереженнями.";
    public async Task<TripReportData> Read(int actor, string from, string to, int[] ids, CancellationToken ct, string view = "combined")
    {
        var range = HistoryReader.Range(from, to);
        if (view is not ("combined" or "stops" or "daily" or "summary")) throw new ManagementException(400, "Невідомий вид звіту.");
        if (view == "daily" && from != to) throw new ManagementException(400, "Для добового звіту оберіть один день.");
        var summary = new List<TripSummaryRow>();
        var locations = new ReportLocations(geocoder);
        var vehicles = await access.Vehicles(actor, ids).ToArrayAsync(ct);
        if (vehicles.Length != ids.Length) throw new ManagementException(404, "Транспорт не знайдено або він недоступний.");
        var rows = new List<TripReportRow>(); var totals = new List<TripReportTotal>(); long points = 0;
        foreach (var vehicle in vehicles)
        {
            ct.ThrowIfCancellationRequested();
            var window = view == "daily" ? TripSummary.Window(range.From, vehicle.WorkTime) : range;
            var data = await history.ReadWindow(actor, vehicle.Id, window.From, window.Until, ct);
            var item = TripSummary.Analyze(vehicle, data, window.From, window.Until);
            if (view is "daily" or "summary")
                item = item with { BeginLocation = await locations.Resolve(item.BeginLocation, ct), EndLocation = await locations.Resolve(item.EndLocation, ct) };
            summary.Add(item);
            points += data.PointCount;
            var items = Analyze(vehicle, data);
            if (points > 250000 || rows.Count + items.Length > 20000) throw new ManagementException(422, "Звіт завеликий. Скоротіть період або кількість транспорту.");
            if (view == "stops")
            {
                foreach (var stop in items.Where(r => r.Kind == "stop"))
                    rows.Add(stop with { Location = await locations.Resolve(FormattableString.Invariant($"{stop.Latitude:0.######}, {stop.Longitude:0.######}"), ct) });
            }
            else rows.AddRange(items);
            var speeds = data.Tracks.SelectMany(t => t).Select(p => p.Speed!.Value).ToArray();
            totals.Add(new(vehicle, data.Trips.Length, items.Count(r => r.Kind == "stop"), data.Trips.Sum(t => t.DurationSeconds), items.Where(r => r.Kind == "stop").Sum(r => r.DurationSeconds), data.DistanceMeters, data.PointCount, data.InvalidPointCount, data.GapCount, speeds.Length == 0 ? null : speeds.Average(), speeds.Length == 0 ? null : speeds.Max()));
        }
        await access.VerifyVehicles(actor, vehicles, ct);
        return new(from, to, rows.OrderBy(r => r.Begin).ThenBy(r => r.Vehicle.Id).ThenBy(r => r.Kind).ToArray(), totals.ToArray(), view, summary.ToArray());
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
        using var book = new XLWorkbook();
        foreach (var kind in report.View is "daily" or "summary" ? Array.Empty<string>() : report.View == "stops" ? new[] { "stop" } : new[] { "trip", "stop" })
        {
            var sheet = book.AddWorksheet(kind == "trip" ? "Поїздки" : "Стоянки"); Setup(sheet, 10, report);
            string[] headers = ["Транспорт", "Держ. номер", "Марка / тип", "Автоколона", "Початок (GPS)", "Кінець (GPS)", "Тривалість", "Пробіг, км", "Місце / координати початку", "Межі спостереження"];
            for (var c = 0; c < headers.Length; c++) sheet.Cell(6, c + 1).Value = headers[c];
            var row = 7;
            foreach (var item in report.Rows.Where(r => r.Kind == kind))
            {
                ct.ThrowIfCancellationRequested(); var v = item.Vehicle;
                sheet.Cell(row, 1).Value = v.Name; sheet.Cell(row, 2).Value = v.LicenseNo ?? "";
                sheet.Cell(row, 3).Value = string.Join(" / ", new[] { v.Brand, v.Type }.Where(s => !string.IsNullOrEmpty(s))); sheet.Cell(row, 4).Value = v.Motorcade ?? "";
                GeozoneReport.SetTime(sheet.Cell(row, 5), item.Begin); GeozoneReport.SetTime(sheet.Cell(row, 6), item.End);
                Duration(sheet.Cell(row, 7), item.DurationSeconds); sheet.Cell(row, 8).Value = item.DistanceMeters / 1000d; sheet.Cell(row, 8).Style.NumberFormat.Format = "0.000";
                sheet.Cell(row, 9).Value = item.Location ?? FormattableString.Invariant($"{item.Latitude}, {item.Longitude}"); sheet.Cell(row, 10).Value = Bounds(item); row++;
            }
            GeozoneReport.Finish(sheet, 10, row - 1);
        }
        if (report.View is "daily" or "summary")
        {
            var sheet = book.AddWorksheet("Зведення"); Setup(sheet, 12, report);
            string[] headers = ["Транспорт", "Держ. номер", "Марка / тип", "Автоколона / зміна", "Робочий графік", "Інтервал розрахунку", "Початок (GPS)", "Місце початку", "Кінець (GPS)", "Місце кінця", "Пробіг, км", "Примітка"];
            for (var c = 0; c < headers.Length; c++) sheet.Cell(6, c + 1).Value = headers[c];
            var row = 7;
            foreach (var item in report.Summary ?? [])
            {
                ct.ThrowIfCancellationRequested(); var v = item.Vehicle;
                sheet.Cell(row, 1).Value = v.Name; sheet.Cell(row, 2).Value = v.LicenseNo ?? "";
                sheet.Cell(row, 3).Value = $"{v.Brand} / {v.Type}"; sheet.Cell(row, 4).Value = $"{v.Motorcade} / {v.Dept}";
                sheet.Cell(row, 5).Value = v.WorkTime ?? "";
                sheet.Cell(row, 6).Value = $"{item.WindowFrom:yyyy-MM-dd HH:mm} — {item.WindowUntil:yyyy-MM-dd HH:mm} (кінець не включено)";
                GeozoneReport.SetTime(sheet.Cell(row, 7), item.Begin); sheet.Cell(row, 8).Value = item.BeginLocation;
                GeozoneReport.SetTime(sheet.Cell(row, 9), item.End); sheet.Cell(row, 10).Value = item.EndLocation;
                sheet.Cell(row, 11).Value = item.DistanceMeters / 1000d; sheet.Cell(row, 11).Style.NumberFormat.Format = "0.000";
                sheet.Cell(row, 12).Value = item.Begin == null ? "Поїздок не виявлено" : "Межі за GPS-спостереженнями"; row++;
            }
            GeozoneReport.Finish(sheet, 12, row - 1);
            sheet.Columns(8, 10).Width = 30; if (row > 7) sheet.Rows(7, row - 1).Height = 90;
        }
        var summary = book.AddWorksheet("Підсумки"); Setup(summary, 12, report);
        string[] titles = ["Транспорт", "Держ. номер", "Поїздки", "Стоянки", "Час поїздок", "Час стоянок", "Пробіг, км", "GPS-позиції", "Некоректні позиції", "Розриви GPS", "Середня швидкість GPS, км/год", "Максимальна швидкість, км/год"];
        for (var c = 0; c < titles.Length; c++) summary.Cell(6, c + 1).Value = titles[c];
        var r = 7;
        foreach (var total in report.Totals)
        {
            ct.ThrowIfCancellationRequested(); summary.Cell(r, 1).Value = total.Vehicle.Name; summary.Cell(r, 2).Value = total.Vehicle.LicenseNo ?? "";
            summary.Cell(r, 3).Value = total.Trips; summary.Cell(r, 4).Value = total.Stops; Duration(summary.Cell(r, 5), total.TripSeconds); Duration(summary.Cell(r, 6), total.StopSeconds);
            summary.Cell(r, 7).Value = total.DistanceMeters / 1000d; summary.Cell(r, 8).Value = total.Points; summary.Cell(r, 9).Value = total.InvalidPoints; summary.Cell(r, 10).Value = total.Gaps;
            if (total.AverageSpeed is double average) { summary.Cell(r, 11).Value = average; summary.Cell(r, 11).Style.NumberFormat.Format = "0.0"; }
            if (total.MaxSpeed is int maximum) summary.Cell(r, 12).Value = maximum;
            r++;
        }
        GeozoneReport.Finish(summary, 12, r - 1); summary.Cell(r, 1).Value = "Разом";
        for (var c = 3; c <= 10; c++) summary.Cell(r, c).Value = summary.Column(c).Cells(7, r - 1).Sum(cell => cell.GetDouble());
        summary.Range(7, 5, r, 6).Style.NumberFormat.Format = "[h]:mm:ss"; summary.Range(7, 7, r, 7).Style.NumberFormat.Format = "0.000";
        summary.Row(r).Style.Font.Bold = true; summary.PageSetup.PrintAreas.Clear(); summary.PageSetup.PrintAreas.Add(1, 1, r, 12);
        using var stream = new MemoryStream(); ct.ThrowIfCancellationRequested(); book.SaveAs(stream); ct.ThrowIfCancellationRequested(); return stream.ToArray();
    }
    public static string Title(string view) => view switch { "daily" => "Добовий звіт по транспорту", "summary" => "Зведений звіт по транспорту", "stops" => "Звіт по стоянках", _ => "Звіт по поїздках і стоянках" };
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
