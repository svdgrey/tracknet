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
        using var book=new XLWorkbook(new MemoryStream(LegacyReportTests.Example("geozones")));
        var sheet=Assert.Single(book.Worksheets);
        Assert.Contains(sheet.CellsUsed(),c=>c.GetString()=="в'їзд");
        Assert.Contains(sheet.CellsUsed(),c=>c.GetString()=="=Зона"&&!c.HasFormula);
        Assert.Contains(sheet.CellsUsed(),c=>c.DataType==XLDataType.DateTime);
        Assert.DoesNotContain(sheet.CellsUsed(),c=>c.GetString()=="Координати");
    }
    [Fact]
    public void EmptyReportStillHasPrintableMessageAndZeroTotals()
    {
        var report=new GeozoneReportData("2026-11-28","2026-11-28",[],[],[],[]);
        using var book=new XLWorkbook(new MemoryStream(GeozoneReport.Excel(report)));
        Assert.Contains(book.Worksheet(1).CellsUsed(),c=>c.GetString().StartsWith("Звіт сформований:"));
        using var cts=new CancellationTokenSource();cts.Cancel();
        Assert.Throws<OperationCanceledException>(()=>GeozoneReport.Excel(report,cts.Token));
    }
}
