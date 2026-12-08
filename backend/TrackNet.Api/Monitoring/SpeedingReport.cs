using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using TrackNet.Api.Users;
using TrackNet.Data;

namespace TrackNet.Api.Monitoring;

public sealed record SpeedingEpisode(DateTime Begin, DateTime End, DateTime PeakTime,
    int PeakSpeed, int Points, decimal? Latitude, decimal? Longitude);
public sealed record SpeedingVehicle(ReportVehicle Vehicle, int Points, int InvalidSpeeds, SpeedingEpisode[] Episodes);
public sealed record SpeedingReportData(string From, string To, int MaxSpeed, SpeedingVehicle[] Vehicles);

public sealed class SpeedingReport(HistoryReader history, GeozoneReport access)
{
    public static int ValidateLimit(int? limit)
    {
        if (limit is null or < 1 or > 300)
            throw new ManagementException(400, "Вкажіть максимальну швидкість: ціле число від 1 до 300 км/год.");
        return limit.Value;
    }

    public async Task<SpeedingReportData> Read(int actor, string from, string to, int[] ids, int limit, CancellationToken ct)
    {
        ValidateLimit(limit);
        var range = HistoryReader.Range(from, to);
        var vehicles = await access.Vehicles(actor, ids).ToArrayAsync(ct);
        if (vehicles.Length != ids.Length)
            throw new ManagementException(404, "Транспорт не знайдено або він недоступний.");

        var result = new List<SpeedingVehicle>();
        foreach (var vehicle in vehicles)
        {
            ct.ThrowIfCancellationRequested();
            var points = await history.ReadRawWindow(actor, vehicle.Id, range.From, range.Until, ct);
            result.Add(Analyze(vehicle, points, limit, ct));
            CheckSize(result);
        }
        await access.VerifyVehicles(actor, vehicles, ct);
        return new(from, to, limit, result.ToArray());
    }

    public static void CheckSize(IEnumerable<SpeedingVehicle> vehicles)
    {
        var all = vehicles.ToArray();
        if (all.Sum(v => (long)v.Points) > 250000 || all.Sum(v => (long)v.Episodes.Length) > 20000)
            throw new ManagementException(422, "Звіт завеликий. Скоротіть період або кількість транспорту.");
    }

    public static SpeedingVehicle Analyze(ReportVehicle vehicle, IReadOnlyList<PositionPoint> points,
        int limit, CancellationToken ct = default)
    {
        ValidateLimit(limit);
        var episodes = new List<SpeedingEpisode>();
        PositionPoint? first = null, last = null, peak = null;
        DateTime? previousTime = null;
        var count = 0;
        var invalidSpeeds = 0;

        void Finish()
        {
            if (first is null) return;
            episodes.Add(new(first.Time, last!.Time, peak!.Time, peak.Speed!.Value,
                count, peak.Latitude, peak.Longitude));
            first = last = peak = null;
            count = 0;
        }

        foreach (var point in points)
        {
            ct.ThrowIfCancellationRequested();
            if (previousTime.HasValue && point.Time <= previousTime.Value)
                throw new ManagementException(422, "GPS-точки мають неоднозначний порядок часу. Неможливо сформувати звіт.");
            if (previousTime.HasValue && point.Time - previousTime.Value > TimeSpan.FromMinutes(15)) Finish();
            previousTime = point.Time;
            if (point.Speed is null or < 0)
            {
                invalidSpeeds++;
                Finish();
                continue;
            }
            if (point.Speed <= limit)
            {
                Finish();
                continue;
            }
            first ??= point;
            last = point;
            if (peak is null || point.Speed > peak.Speed) peak = point;
            count++;
        }
        Finish();
        return new(vehicle, points.Count, invalidSpeeds, episodes.ToArray());
    }

    public static byte[] Excel(SpeedingReportData report, CancellationToken ct = default)
    {
        ValidateLimit(report.MaxSpeed);
        CheckSize(report.Vehicles);
        var period = HistoryReader.Range(report.From, report.To);
        using var book = new XLWorkbook();
        foreach (var vehicle in report.Vehicles)
        {
            ct.ThrowIfCancellationRequested();
            var sheet = book.AddWorksheet($"Швидкість {vehicle.Vehicle.Id}");
            sheet.Style.Font.FontName = "Arial";
            sheet.Style.Font.FontSize = 10;
            sheet.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            sheet.Style.Alignment.WrapText = true;
            sheet.ShowGridLines = false;
            double[] widths = [6, 23, 23, 23, 14, 14, 12, 28];
            for (var i = 0; i < widths.Length; i++) sheet.Column(i + 1).Width = widths[i];

            sheet.Range("A1:H1").Merge().Value = "Звіт про перевищення швидкості";
            sheet.Range("A1:H1").Style.Font.Bold = true;
            sheet.Range("A1:H1").Style.Font.FontSize = 16;
            sheet.Range("A1:H3").Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            sheet.Row(1).Height = 26;
            sheet.Range("A2:H2").Merge().Value = $"Період: {period.From:dd.MM.yyyy HH:mm} — {period.Until.AddMinutes(-1):dd.MM.yyyy HH:mm}";
            sheet.Range("A3:H3").Merge().Value = $"Максимальна дозволена швидкість: {report.MaxSpeed} км/год";
            sheet.Range("A4:H4").Merge().Value = $"Транспорт: {vehicle.Vehicle.Name} · Держ. номер: {vehicle.Vehicle.LicenseNo}";
            sheet.Range("A5:H5").Merge().Value = $"Марка: {vehicle.Vehicle.Brand} · Тип: {vehicle.Vehicle.Type} · Автоколона: {vehicle.Vehicle.Motorcade}";
            sheet.Rows(4, 5).Height = 28;
            sheet.Range("A6:H6").Merge().Value = "Початок і кінець — перша й остання GPS-точки перевищення. Розриви понад 15 хв розділено. Координати — у момент максимальної швидкості.";
            sheet.Row(6).Height = 32;
            sheet.Range("A7:H7").Merge().Value = $"Епізодів: {vehicle.Episodes.Length} · GPS-точок: {vehicle.Points} · Без коректної швидкості: {vehicle.InvalidSpeeds}";

            string[] headers = ["№", "Початок", "Кінець", "Час максимальної швидкості", "Макс. швидкість, км/год", "Перевищення, км/год", "GPS-точок", "Координати"];
            for (var i = 0; i < headers.Length; i++) sheet.Cell(9, i + 1).Value = headers[i];
            sheet.Row(9).Height = 34;
            sheet.Range("A9:H9").Style.Font.Bold = true;
            sheet.Range("A9:H9").Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            var row = 10;
            foreach (var episode in vehicle.Episodes)
            {
                ct.ThrowIfCancellationRequested();
                sheet.Cell(row, 1).Value = row - 9;
                GeozoneReport.SetTime(sheet.Cell(row, 2), episode.Begin);
                GeozoneReport.SetTime(sheet.Cell(row, 3), episode.End);
                GeozoneReport.SetTime(sheet.Cell(row, 4), episode.PeakTime);
                sheet.Range(row, 2, row, 4).Style.NumberFormat.Format = "dd.MM.yyyy hh:mm:ss";
                sheet.Cell(row, 5).Value = episode.PeakSpeed;
                sheet.Cell(row, 6).Value = episode.PeakSpeed - report.MaxSpeed;
                sheet.Cell(row, 7).Value = episode.Points;
                var coordinates = sheet.Cell(row, 8);
                if (episode.Latitude is >= -90 and <= 90 && episode.Longitude is >= -180 and <= 180)
                {
                    var text = FormattableString.Invariant($"{episode.Latitude:0.######}, {episode.Longitude:0.######}");
                    coordinates.Value = text;
                    coordinates.SetHyperlink(new XLHyperlink("https://www.google.com/maps/search/?api=1&query=" + Uri.EscapeDataString(text)));
                    coordinates.Style.Font.FontColor = XLColor.Blue;
                    coordinates.Style.Font.Underline = XLFontUnderlineValues.Single;
                }
                else coordinates.Value = "Координати відсутні";
                sheet.Row(row++).Height = 30;
            }
            if (vehicle.Episodes.Length == 0)
            {
                sheet.Range(row, 1, row, 8).Merge().Value = vehicle.Points == 0
                    ? "GPS-даних за обраний період немає." : "Перевищень серед точок із коректною швидкістю не зафіксовано.";
                row++;
            }
            var table = sheet.Range(9, 1, row - 1, 8);
            table.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
            table.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            sheet.Range(row, 1, row, 8).Merge().Value = $"Звіт сформований: {DateTime.UtcNow:dd.MM.yyyy HH:mm} UTC";
            sheet.SheetView.FreezeRows(9);
            sheet.PageSetup.PaperSize = XLPaperSize.A4Paper;
            sheet.PageSetup.PageOrientation = XLPageOrientation.Landscape;
            sheet.PageSetup.FitToPages(1, 0);
            sheet.PageSetup.SetRowsToRepeatAtTop(1, 9);
            sheet.PageSetup.Margins.Left = sheet.PageSetup.Margins.Right = 20d / 72;
            sheet.PageSetup.PrintAreas.Add(1, 1, row, 8);
        }
        ct.ThrowIfCancellationRequested();
        using var output = new MemoryStream();
        book.SaveAs(output);
        return output.ToArray();
    }
}
