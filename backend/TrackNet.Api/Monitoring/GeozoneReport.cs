using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using TrackNet.Api.Users;
using TrackNet.Api.Vehicles;
using TrackNet.Data;

namespace TrackNet.Api.Monitoring;

public sealed record ReportVehicle(int Id, string Name, string? LicenseNo, string? Brand, string? Type, string? Motorcade, string? WorkTime = null, string? Dept = null);
public sealed record ReportZone(int Id, string Name);
public sealed record ReportEvent(ReportVehicle Vehicle, ZoneEvent Event);
public sealed record ReportTotal(ReportVehicle Vehicle, int Entries, int Exits, int Observations, int Points, int InvalidPoints, int Gaps);
public sealed record GeozoneReportData(string From, string To, ReportZone[] Zones, ReportTotal[] Totals, int[] SkippedZoneIds, ReportEvent[] Rows);

public sealed class GeozoneReport(TrackNetDbContext db, VehicleReader visibility, GeozoneHistoryReader history)
{
    public static int[] ParseIds(string? value, int max)
    {
        var parts = value?.Split(',') ?? [];
        if (parts.Length == 0 || parts.Length > max || parts.Any(p => !int.TryParse(p, out var id) || id <= 0))
            throw new ManagementException(400, $"Оберіть від 1 до {max} елементів.");
        return parts.Select(int.Parse).Distinct().Order().ToArray();
    }
    public IQueryable<ReportVehicle> Vehicles(int actor, int[] ids) => visibility.VisibleVehicles(actor).Where(v => ids.Contains(v.Id)).OrderBy(v => v.Id)
        .Select(v => new ReportVehicle(v.Id, v.Name, v.LicenseNo, v.Brand == null ? null : v.Brand.Value, v.Type == null ? null : v.Type.Value, v.Motorcade == null ? null : v.Motorcade.Value, v.DriverWorkTime, v.Dept == null ? null : v.Dept.Value));
    public async Task<GeozoneReportData> Read(int actor, string from, string to, int[] vehicleIds, int[] zoneIds, CancellationToken ct)
    {
        HistoryReader.Range(from, to);
        var vehicles = await Vehicles(actor, vehicleIds).ToArrayAsync(ct);
        if (vehicles.Length != vehicleIds.Length) throw new ManagementException(404, "Транспорт не знайдено або він недоступний.");
        var zoneQuery = db.Geozones.AsNoTracking().Where(z => zoneIds.Contains(z.Id)).OrderBy(z => z.Id).Select(z => new HistoryZone(z.Id, z.Name, z.Shapes));
        var zones = await zoneQuery.ToArrayAsync(ct);
        if (zones.Length != zoneIds.Length) throw new ManagementException(404, "Геозону не знайдено.");
        var totals = new List<ReportTotal>(); var rows = new List<ReportEvent>(); var skipped = new HashSet<int>(); long points = 0;
        foreach (var vehicle in vehicles)
        {
            ct.ThrowIfCancellationRequested();
            var result = await history.ReadSelected(actor, vehicle.Id, from, to, zoneIds, ct);
            points += result.PointCount;
            if (points > 250000 || points * zoneIds.Length > 5_000_000 || rows.Count + result.Events.Length > 20000)
                throw new ManagementException(422, "Звіт завеликий. Скоротіть період або кількість транспорту / геозон.");
            totals.Add(new(vehicle, result.Events.Count(e => e.Kind == "enter"), result.Events.Count(e => e.Kind == "exit"), result.Events.Count(e => e.Kind == "observedInside"), result.PointCount, result.InvalidPointCount, result.GapCount));
            rows.AddRange(result.Events.Select(e => new ReportEvent(vehicle, e))); skipped.UnionWith(result.SkippedZoneIds);
        }
        var currentZones = await zoneQuery.ToArrayAsync(ct);
        if (!zones.SequenceEqual(currentZones)) throw new ManagementException(409, "Геозони змінилися. Сформуйте звіт повторно.");
        await VerifyVehicles(actor, vehicles, ct);
        return new(from, to, zones.Select(z => new ReportZone(z.Id, z.Name)).ToArray(), totals.ToArray(), skipped.Order().ToArray(), rows.OrderBy(r => r.Event.Time).ThenBy(r => r.Event.ZoneId).ThenBy(r => r.Vehicle.Id).ToArray());
    }
    public async Task VerifyVehicles(int actor, ReportVehicle[] expected, CancellationToken ct)
    {
        var current = await Vehicles(actor, expected.Select(v => v.Id).ToArray()).ToArrayAsync(ct);
        if (current.Length != expected.Length) throw new ManagementException(404, "Транспорт більше недоступний.");
        if (!current.SequenceEqual(expected)) throw new ManagementException(409, "Дані транспорту змінилися. Сформуйте звіт повторно.");
    }
    public static string Label(string kind) => kind == "enter" ? "В’їзд" : kind == "exit" ? "Виїзд" : "В зоні — час в’їзду невідомий";
    public const string Note = "Поточні межі геозон. Час — як у GPS. Перехід відбувся між попередньою та поточною GPS-точками; точний час невідомий. Перерви понад 15 хвилин не з’єднуються.";
    public static byte[] Excel(GeozoneReportData report, CancellationToken ct = default)
    {
        using var book = new XLWorkbook();
        var sheet = book.AddWorksheet("Події");
        Setup(sheet, 10, report);
        string[] headers = ["№", "Транспорт", "Держ. номер", "Марка / тип", "Автоколона", "Геозона", "Подія", "Попередня GPS-точка", "Час події (GPS)", "Координати"];
        for (var c = 0; c < headers.Length; c++) sheet.Cell(6, c + 1).Value = headers[c];
        var row = 7;
        foreach (var item in report.Rows)
        {
            ct.ThrowIfCancellationRequested(); var e = item.Event; var v = item.Vehicle;
            sheet.Cell(row, 1).Value = row - 6; sheet.Cell(row, 2).Value = v.Name;
            sheet.Cell(row, 3).Value = v.LicenseNo ?? ""; sheet.Cell(row, 4).Value = string.Join(" / ", new[] { v.Brand, v.Type }.Where(s => !string.IsNullOrEmpty(s)));
            sheet.Cell(row, 5).Value = v.Motorcade ?? ""; sheet.Cell(row, 6).Value = e.ZoneName;
            sheet.Cell(row, 7).Value = Label(e.Kind);
            // Dates older than Excel's date system remain explicit ISO text.
            SetTime(sheet.Cell(row, 8), e.PreviousTime); SetTime(sheet.Cell(row, 9), e.Time);
            sheet.Cell(row, 10).Value = FormattableString.Invariant($"{e.Latitude}, {e.Longitude}"); row++;
        }
        Finish(sheet, 10, row - 1);
        sheet.Columns(8, 9).Width = 22; sheet.Column(1).Width = 6; sheet.Column(7).Width = 28;
        var summary = book.AddWorksheet("Підсумки"); Setup(summary, 8, report);
        string[] totalsHeaders = ["Транспорт", "Держ. номер", "В’їзди", "Виїзди", "Спостереження в зоні", "GPS-позиції", "Некоректні позиції", "Розриви GPS"];
        for (var c = 0; c < totalsHeaders.Length; c++) summary.Cell(6, c + 1).Value = totalsHeaders[c];
        row = 7;
        foreach (var t in report.Totals)
        {
            summary.Cell(row, 1).Value = t.Vehicle.Name; summary.Cell(row, 2).Value = t.Vehicle.LicenseNo ?? "";
            int[] values = [t.Entries, t.Exits, t.Observations, t.Points, t.InvalidPoints, t.Gaps];
            for (var c = 0; c < values.Length; c++) summary.Cell(row, c + 3).Value = values[c]; row++;
        }
        Finish(summary, 8, row - 1);
        summary.Cell(row, 1).Value = "Разом";
        for (var c = 3; c <= 8; c++) summary.Cell(row, c).Value = summary.Column(c).Cells(7, row - 1).Sum(cell => cell.GetDouble());
        summary.Range(row, 1, row, 8).Style.Font.Bold = true; summary.PageSetup.PrintAreas.Clear(); summary.PageSetup.PrintAreas.Add(1, 1, row, 8);
        using var stream = new MemoryStream(); ct.ThrowIfCancellationRequested(); book.SaveAs(stream); ct.ThrowIfCancellationRequested(); return stream.ToArray();
    }
    internal static void SetTime(IXLCell cell, DateTime? time)
    {
        if (!time.HasValue) { cell.Value = "Невідомо"; return; }
        if (time.Value.Year < 1900) cell.Value = time.Value.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        else { cell.Value = time.Value; cell.Style.DateFormat.Format = "yyyy-mm-dd hh:mm:ss"; }
    }
    private static void Setup(IXLWorksheet sheet, int columns, GeozoneReportData report)
    {
        sheet.Style.Font.FontName = "Calibri"; sheet.Style.Font.FontSize = 11;
        sheet.Columns(1, columns).Width = 22;
        sheet.Range(1, 1, 1, columns).Merge().Value = "Звіт по контрольним зонам";
        sheet.Row(1).Height = 30; sheet.Row(1).Style.Font.FontSize = 18; sheet.Row(1).Style.Font.Bold = true;
        sheet.Range(2, 1, 2, columns).Merge().Value = $"Період: {report.From} — {report.To} (включно)";
        sheet.Range(3, 1, 3, columns).Merge().Value = "Геозони: " + string.Join(", ", report.Zones.Select(z => z.Name));
        sheet.Range(4, 1, 4, columns).Merge().Value = Note;
        sheet.Range(5, 1, 5, columns).Merge().Value = $"В’їзди: {report.Totals.Sum(t => t.Entries)} · Виїзди: {report.Totals.Sum(t => t.Exits)} · Пропущені геозони: {string.Join(", ", report.SkippedZoneIds)} · Некоректні позиції: {report.Totals.Sum(t => t.InvalidPoints)} · Розриви: {report.Totals.Sum(t => t.Gaps)}";
        sheet.Rows(3, 5).Style.Alignment.WrapText = true; sheet.Row(3).Height = 45; sheet.Row(4).Height = 42; sheet.Row(5).Height = 30;
        sheet.SheetView.FreezeRows(6);
        sheet.PageSetup.PaperSize = XLPaperSize.A4Paper; sheet.PageSetup.PageOrientation = XLPageOrientation.Landscape;
        sheet.PageSetup.FitToPages(1, 0); sheet.PageSetup.SetRowsToRepeatAtTop(1, 6);
        sheet.PageSetup.Margins.Top = .35; sheet.PageSetup.Margins.Bottom = .35; sheet.PageSetup.Margins.Left = .25; sheet.PageSetup.Margins.Right = .25;
        sheet.PageSetup.Footer.Center.AddText(XLHFPredefinedText.PageNumber);
    }
    internal static void Finish(IXLWorksheet sheet, int columns, int last)
    {
        sheet.Range(6, 1, 6, columns).Style.Fill.BackgroundColor = XLColor.FromHtml("#3c454a");
        sheet.Range(6, 1, 6, columns).Style.Font.FontColor = XLColor.White; sheet.Row(6).Style.Font.Bold = true; sheet.Row(6).Height = 32;
        if (last < 7) { sheet.Range(7, 1, 7, columns).Merge().Value = "Подій за цей період немає."; last = 7; }
        else sheet.Range(6, 1, last, columns).SetAutoFilter();
        sheet.Range(6, 1, last, columns).Style.Alignment.WrapText = true;
        sheet.Range(6, 1, last, columns).Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        sheet.Rows(7, last).Height = 42;
        sheet.Range(6, 1, last, columns).Style.Border.BottomBorder = XLBorderStyleValues.Hair;
        for (var row = 8; row <= last; row += 2) sheet.Range(row, 1, row, columns).Style.Fill.BackgroundColor = XLColor.FromHtml("#f3f5f6");
        sheet.PageSetup.PrintAreas.Add(1, 1, last, columns);
    }
}
