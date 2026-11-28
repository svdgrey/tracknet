using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using TrackNet.Api.Monitoring;
using TrackNet.Api.Users;
using Xunit;

namespace TrackNet.Api.Tests;

public class GeozoneReportTests
{
    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("0")] [InlineData("-1")] [InlineData("1,x")] [InlineData("1,2,3")]
    public void InvalidOrExcessiveSelectionsAreRejected(string? value) => Assert.Equal(400, Assert.Throws<ManagementException>(() => GeozoneReport.ParseIds(value, 2)).Status);
    [Fact]
    public void ExcelHasTypedDatesSafeTextTotalsFiltersAndPrintSettings()
    {
        var vehicle = new ReportVehicle(1, "=HYPERLINK(\"https://example.test\")", "00123", "Марка", "Тип", "Колона");
        var time = new DateTime(2001, 12, 15, 12, 30, 0);
        var report = new GeozoneReportData("2001-12-15", "2001-12-16", [new(2, "+Zone")], [new(vehicle, 1, 0, 1, 3, 1, 0)], [3],
            [new(vehicle, new(2, "+Zone", "enter", time, time.AddMinutes(-1), 50, 30)), new(vehicle, new(2, "+Zone", "observedInside", time.AddHours(1), null, 50, 30))]);
        var bytes = GeozoneReport.Excel(report);
        using var stream = new MemoryStream(bytes); using var book = new XLWorkbook(stream);
        var sheet = book.Worksheet("Події");
        Assert.Equal(2, book.Worksheets.Count);
        Assert.Equal(vehicle.Name, sheet.Cell("B7").GetString()); Assert.False(sheet.Cell("B7").HasFormula);
        Assert.Equal("00123", sheet.Cell("C7").GetString()); Assert.Equal(XLDataType.Text, sheet.Cell("C7").DataType);
        Assert.Equal(time, sheet.Cell("I7").GetDateTime()); Assert.Equal("Невідомо", sheet.Cell("H8").GetString());
        Assert.True(sheet.AutoFilter.IsEnabled); Assert.Equal(6, sheet.SheetView.SplitRow);
        Assert.Equal(XLPageOrientation.Landscape, sheet.PageSetup.PageOrientation); Assert.Equal(XLPaperSize.A4Paper, sheet.PageSetup.PaperSize);
        Assert.Equal(1, sheet.PageSetup.PagesWide); Assert.Equal(0, sheet.PageSetup.PagesTall);
        Assert.Equal(6, sheet.PageSetup.LastRowToRepeatAtTop); Assert.Single(sheet.PageSetup.PrintAreas);
        Assert.Equal(1, book.Worksheet("Підсумки").Cell("C8").GetDouble());
        Assert.Equal(1, book.Worksheet("Підсумки").Cell("E8").GetDouble());
        using var package = SpreadsheetDocument.Open(new MemoryStream(bytes), false);
        Assert.Empty(new OpenXmlValidator().Validate(package));
    }
    [Fact]
    public void EmptyReportStillHasPrintableMessageAndZeroTotals()
    {
        var vehicle = new ReportVehicle(1, "Машина", null, null, null, null);
        var report = new GeozoneReportData("2001-12-15", "2001-12-15", [new(2,"Зона")], [new(vehicle,0,0,0,0,0,0)], [], []);
        using var book = new XLWorkbook(new MemoryStream(GeozoneReport.Excel(report)));
        Assert.Equal("Подій за цей період немає.", book.Worksheet("Події").Cell("A7").GetString());
        Assert.Equal(0, book.Worksheet("Підсумки").Cell("C8").GetDouble());
        using var cts = new CancellationTokenSource(); cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => GeozoneReport.Excel(report, cts.Token));
    }
}
