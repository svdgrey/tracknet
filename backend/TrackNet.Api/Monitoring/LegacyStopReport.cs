using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using System.Globalization;
using TrackNet.Api.Users;
using TrackNet.Data;

namespace TrackNet.Api.Monitoring;

/// <summary>Compatibility with Java MobileLegend.BuildSteps and VehiclesPeriodTripStopsReport.</summary>
public static class LegacyStopReport
{
    public static (TripReportRow[] Rows,TripReportTotal Total) Analyze(ReportVehicle vehicle,IReadOnlyList<PositionPoint> points)
    {
        if (points.Any(p => p.Speed is null))
        {
            // Unknown navigation is a gap, never an invented stop or a bridge
            // between trips. The original algorithm remains intact within each part.
            var parts = LegacyTripAlgorithms.KnownSegments(points).Select(part => Analyze(vehicle, part)).ToArray();
            var known = points.Where(p => p.Speed != null).ToArray();
            return (parts.SelectMany(part => part.Rows).ToArray(), new(vehicle,
                parts.Sum(p => p.Total.Trips), parts.Sum(p => p.Total.Stops),
                parts.Sum(p => p.Total.TripSeconds), parts.Sum(p => p.Total.StopSeconds),
                known.Sum(p => (long)p.Distance), points.Count, points.Count - known.Length,
                points.Count(p => p.Speed == null),
                known.Length == 0 ? 0 : known.Sum(p => (long)p.Speed!.Value) / known.Length,
                known.Length == 0 ? 0 : known.Max(p => p.Speed),
                parts.Sum(p => p.Total.FullTripSeconds ?? 0)));
        }
        var runs=new List<(bool Move,int Start,int End)>();
        var start=0;
        for(var i=1;i<points.Count;i++)if((points[i].Speed>4)!=(points[start].Speed>4)){runs.Add((points[start].Speed>4,start,i));start=i;}
        if(points.Count>0)runs.Add((points[start].Speed>4,start,points.Count-1));
        var trips=new List<(int Start,int End)>();int? active=null;
        foreach(var run in runs){
            var seconds=(long)(points[run.End].Time-points[run.Start].Time).TotalSeconds;
            if(run.Move){
                if(active is null){if(seconds<60)continue;trips.Add((run.Start,run.End));active=trips.Count-1;}
                else trips[active.Value]=(trips[active.Value].Start,run.End);
            }else if(seconds>300)active=null;
        }
        var rows=new List<TripReportRow>();
        for(var i=1;i<trips.Count;i++){
            var previous=points[trips[i-1].End];var next=points[trips[i].Start];
            // The legacy report uses the previous trip's final GPS observation, including long gaps.
            rows.Add(new(vehicle,"stop",previous.Time,next.Time,(long)(next.Time-previous.Time).TotalSeconds,0,
                previous.Latitude??decimal.MinValue,previous.Longitude??decimal.MinValue,false,false));
        }
        var full=trips.Count==0?0:(long)(points[trips[^1].End].Time-points[trips[0].Start].Time).TotalSeconds;
        var moving=trips.Sum(t=>(long)(points[t.End].Time-points[t.Start].Time).TotalSeconds);
        var speedSum=points.Sum(p=>(long)p.Speed!.Value);
        return (rows.ToArray(),new(vehicle,trips.Count,rows.Count,moving,rows.Sum(r=>r.DurationSeconds),points.Sum(p=>(long)p.Distance),points.Count,0,0,
            points.Count==0?0:speedSum/points.Count,points.Count==0?0:Math.Max(0,points.Max(p=>p.Speed!.Value)),full));
    }
    private static string Duration(long seconds)
    {
        var hours=seconds/3600;var minutes=seconds/60%60;
        return string.Join(" ",new[]{hours>0?$"{hours} ч":null,minutes>0?$"{minutes} мин":null}.Where(s=>s!=null));
    }
    public static byte[] Excel(TripReportData report, CancellationToken ct)
    {
        using var book = new XLWorkbook();
        int[] widths = [860,43,817,3010,860,2580,1290,2150,2150,1290,3440,3440,3440,2150,430,2580,1290,1290,2150,43,903];
        var generated = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv"));
        foreach (var total in report.Totals)
        {
            ct.ThrowIfCancellationRequested();
            var sheet = book.AddWorksheet(report.Totals.Length == 1 ? "vehicles-period-trip-stops" : $"Зупинки {total.Vehicle.Id}");
            // Exact BIFF column widths and row heights from vehicles-period-trip-stops-report.xls.
            // Narrower street/house fields make room for coordinates within the original report width.
            for (var c = 0; c < widths.Length; c++) sheet.Column(c + 1).Width = widths[c] / 256d;
            double[] heights = [17,13,10,20,20,17,14,16];
            for (var r = 0; r < heights.Length; r++) sheet.Row(r + 1).Height = heights[r];
            sheet.Style.Font.FontName = "Arial";
            sheet.Style.Font.FontSize = 8;
            sheet.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            sheet.Style.Alignment.WrapText = true;

            IXLCell Cell(string address, string text, bool border = false, bool center = false, XLColor? color = null)
            {
                var range = sheet.Range(address);
                if (range.RowCount() > 1 || range.ColumnCount() > 1) range.Merge();
                range.FirstCell().Value = text;
                range.Style.Alignment.Horizontal = center ? XLAlignmentHorizontalValues.Center : XLAlignmentHorizontalValues.Left;
                if (border)
                {
                    range.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                    range.Style.Border.OutsideBorderColor = color ?? XLColor.Gray;
                }
                return range.FirstCell();
            }
            void Title(string address, string text)
            {
                Cell(address, text, center: true);
                sheet.Range(address).Style.Font.FontSize = 12;
                sheet.Range(address).Style.Font.Bold = true;
                sheet.Range(address).Style.Alignment.Vertical = XLAlignmentVerticalValues.Top;
            }
            Title("B1:S1", "Звіт по зупинкам");
            var from = DateOnly.ParseExact(report.From, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            var to = DateOnly.ParseExact(report.To, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            Cell("B2:S2", $"с 00:00 {from:dd.MM.yyyy} по  23:59 {to:dd.MM.yyyy}", center: true);
            sheet.Range("B2:S2").Style.Font.FontSize = 10;
            sheet.Range("B2:S2").Style.Alignment.Vertical = XLAlignmentVerticalValues.Top;

            string[] headerRanges = ["B3:D4","E3:F4","G3:H4","I3:J4","K3:K4","L3:M3","N3:P3","Q3:R4","S3:S4","L4","M4","N4:O4","P4"];
            string[] headers = ["Марка","Держ. номер","Тип","Автоколона","Зміна","Час","Швидкість","Пройдений шлях\n(км)","Кількість зупинок","в дорозі","в русі","середня в дорозі (км/ч)","макс. в русі\n(км/ч)"];
            for (var i = 0; i < headers.Length; i++) Cell(headerRanges[i], headers[i], true, true);
            string[] valueRanges = ["B5:D5","E5:F5","G5:H5","I5:J5","K5","L5","M5","N5:O5","P5","Q5:R5","S5"];
            // Jasper exported these as text, including the summary numbers.
            string[] values = [total.Vehicle.Brand ?? "", total.Vehicle.LicenseNo ?? "", total.Vehicle.Type ?? "",
                total.Vehicle.Motorcade ?? "", total.Vehicle.Dept ?? "", Duration(total.FullTripSeconds ?? 0), Duration(total.TripSeconds),
                (total.AverageSpeed ?? 0).ToString("0", CultureInfo.InvariantCulture), (total.MaxSpeed ?? 0).ToString(CultureInfo.InvariantCulture),
                ((float)(total.DistanceMeters / 1000d)).ToString("0.#", CultureInfo.InvariantCulture), total.Stops.ToString(CultureInfo.InvariantCulture)];
            for (var i = 0; i < values.Length; i++) Cell(valueRanges[i], values[i], true, i >= 9);
            Title("B6:S6", "Список зупинок");
            Cell("B7:C8", "№", true, true);
            Cell("D7:G7", "Час", true, true);
            Cell("H7:M7", "адреса", true, true);
            Cell("R7:S8", "Тривалість", true, true);
            Cell("D8:E8", "Початок", true, true);
            Cell("F8:G8", "Кінець", true, true);
            Cell("H8:I8", "город", true, true, XLColor.Black);
            Cell("J8:L8", "вулиця", true, true, XLColor.Black);
            Cell("M8", "будинок", true, true, XLColor.Black);
            Cell("N7:Q8", "Координати", true, true);

            var row = 9;
            var number = 0;
            foreach (var item in report.Rows.Where(r => r.Vehicle.Id == total.Vehicle.Id && r.Kind == "stop"))
            {
                ct.ThrowIfCancellationRequested();
                sheet.Row(row).Height = 20;
                sheet.Range(row, 2, row, 19).Style.Font.FontSize = 10;
                Cell($"B{row}:C{row}", (++number).ToString(CultureInfo.InvariantCulture), true, color: XLColor.Black);
                Cell($"D{row}:E{row}", "", true, color: XLColor.Black).Value = item.Begin;
                Cell($"F{row}:G{row}", "", true, color: XLColor.Black).Value = item.End;
                sheet.Cell(row, 4).Style.NumberFormat.Format = "dd.MM.yyyy hh:mm";
                sheet.Cell(row, 6).Style.NumberFormat.Format = "dd.MM.yyyy hh:mm";
                Cell($"H{row}:I{row}", item.City ?? "", true, color: XLColor.Black);
                Cell($"J{row}:L{row}", item.Road ?? "", true, color: XLColor.Black);
                Cell($"M{row}", item.HouseNumber ?? "", true, color: XLColor.Black);
                Cell($"R{row}:S{row}", Duration(item.DurationSeconds), true, color: XLColor.Black);
                var link = Cell($"N{row}:Q{row}", "", true, color: XLColor.Black);
                if (item.Latitude is >= -90 and <= 90 && item.Longitude is >= -180 and <= 180)
                {
                    var coordinates = FormattableString.Invariant($"{item.Latitude:0.######}, {item.Longitude:0.######}");
                    link.Value = coordinates;
                    link.SetHyperlink(new XLHyperlink("https://www.google.com/maps/search/?api=1&query=" + Uri.EscapeDataString(coordinates)));
                    link.Style.Font.FontColor = XLColor.Blue;
                    link.Style.Font.Underline = XLFontUnderlineValues.Single;
                }
                row++;
            }
            Cell($"C{row}:T{row}", $"Звіт сформований: {generated:dd.MM.yyyy HH:mm}");
            sheet.Row(row).Height = 20;
            sheet.Range(row, 3, row, 20).Style.Font.FontSize = 10;
            sheet.Range(row, 3, row, 20).Style.Alignment.Vertical = XLAlignmentVerticalValues.Top;
            sheet.ShowGridLines = false;
            sheet.PageSetup.PaperSize = XLPaperSize.A4Paper;
            sheet.PageSetup.PageOrientation = XLPageOrientation.Landscape;
            sheet.PageSetup.FitToPages(1, 0);
            sheet.PageSetup.Margins.Left = 20d / 72;
            sheet.PageSetup.Margins.Right = 20d / 72;
            sheet.PageSetup.Margins.Top = 20d / 72;
            sheet.PageSetup.Margins.Bottom = 20d / 72;
            sheet.PageSetup.PrintAreas.Add(1, 1, row, 21);
        }
        using var stream = new MemoryStream();
        ct.ThrowIfCancellationRequested();
        book.SaveAs(stream);
        // ClosedXML adds its padding to Width when saving. BIFF widths already include that
        // padding; preserve the original stored widths, including the one-pixel B/T offsets.
        stream.Position = 0;
        using (var package = SpreadsheetDocument.Open(stream, true))
            foreach (var part in package.WorkbookPart!.WorksheetParts)
                foreach (var column in part.Worksheet.Elements<Columns>().SelectMany(c => c.Elements<Column>()))
                    if (column.Min!.Value <= widths.Length)
                        column.Width = widths[(int)column.Min.Value - 1] / 256d;
        return stream.ToArray();
    }
}
