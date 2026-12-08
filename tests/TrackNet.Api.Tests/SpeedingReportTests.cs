using System.Text.Json;
using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using TrackNet.Api.Monitoring;
using TrackNet.Api.Reports;
using TrackNet.Api.Users;
using TrackNet.Data;
using Xunit;

namespace TrackNet.Api.Tests;

public sealed class SpeedingReportTests
{
    private static readonly ReportVehicle Vehicle = new(1, "=Автомобіль", "АА1234", "Марка", "Тип", "АК1");
    private static readonly DateTime Start = new(2026, 11, 20, 0, 0, 0);
    private static PositionPoint Point(int second, int? speed, decimal? lat = 50.45m) =>
        new(Start.AddSeconds(second), 1, 0, lat, 30.52m, speed, 0, 8, 0);

    [Fact]
    public void StrictThresholdUsesFirstAndLastExceedingObservationsAndEarliestPeak()
    {
        var result = SpeedingReport.Analyze(Vehicle,
            [Point(0,60),Point(1,61),Point(10,80),Point(20,80),Point(30,60),Point(40,65)],60);
        Assert.Equal(2, result.Episodes.Length);
        Assert.Equal(new SpeedingEpisode(Start.AddSeconds(1),Start.AddSeconds(20),Start.AddSeconds(10),80,3,50.45m,30.52m),result.Episodes[0]);
        Assert.Equal(result.Episodes[1].Begin,result.Episodes[1].End);
        Assert.Equal(1,result.Episodes[1].Points);
    }

    [Fact]
    public void MissingSpeedAndGapsSplitEpisodesButMissingCoordinatesDoNotHideSpeeding()
    {
        var result=SpeedingReport.Analyze(Vehicle,
            [Point(0,70),Point(900,71),Point(1801,75),Point(1802,null),Point(1803,99,null),Point(1804,-1)],60);
        Assert.Equal(3,result.Episodes.Length);
        Assert.Equal(2,result.InvalidSpeeds);
        Assert.Equal(2,result.Episodes[0].Points);
        Assert.Null(result.Episodes[2].Latitude);
        Assert.Equal(99,result.Episodes[2].PeakSpeed);
        Assert.Throws<ManagementException>(()=>SpeedingReport.Analyze(Vehicle,[Point(0,70),Point(0,80)],60));
        using var cancellation=new CancellationTokenSource();cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(()=>SpeedingReport.Analyze(Vehicle,[Point(0,70)],60,cancellation.Token));
    }

    [Theory]
    [InlineData(null)] [InlineData(0)] [InlineData(-1)] [InlineData(301)]
    public void ServerRejectsMissingOrInvalidLimits(int? limit)
    {
        Assert.Equal(400,Assert.Throws<ManagementException>(()=>ReportJobEngine.Validate(
            new("speeding",[1],"2026-11-20","2026-11-20",MaxSpeed:limit))).Status);
    }

    [Fact]
    public void LimitSurvivesPersistedRequestAndCheckpointAssembly()
    {
        var request=ReportJobEngine.Validate(new("speeding",[2,1],"2026-11-20","2026-11-20",MaxSpeed:60));
        Assert.Equal(60,JsonSerializer.Deserialize<ReportRequest>(JsonSerializer.Serialize(request,ReportJobStore.Json),ReportJobStore.Json)!.MaxSpeed);
        Assert.Null(ReportJobEngine.Validate(request with {Kind="stops"}).MaxSpeed);
        var first=SpeedingReport.Analyze(Vehicle,[Point(0,61)],60);
        var second=SpeedingReport.Analyze(Vehicle with {Id=2},[],60);
        string Part(SpeedingVehicle v,int limit=60)=>JsonSerializer.Serialize(new SpeedingReportData(request.From,request.To,limit,[v]),ReportJobStore.Json);
        var bytes=ReportJobEngine.Assemble(request,[Part(first),Part(second)],default);
        using var book=new XLWorkbook(new MemoryStream(bytes));
        Assert.Equal(2,book.Worksheets.Count);
        Assert.Equal(409,Assert.Throws<ManagementException>(()=>ReportJobEngine.Assemble(request,[Part(first,80)],default)).Status);
        Assert.Equal(422,Assert.Throws<ManagementException>(()=>ReportJobEngine.Assemble(request,
            [Part(first with {Points=150000}),Part(second with {Points=150000})],default)).Status);
    }

    [Fact]
    public void WorkbookHasGoogleCoordinatesTypedSpeedsOldReportStyleAndPrintSettings()
    {
        var vehicle=SpeedingReport.Analyze(Vehicle,[Point(0,75),Point(20,90)],60);
        var bytes=SpeedingReport.Excel(new("2026-11-20","2026-11-20",60,[vehicle]));
        using var book=new XLWorkbook(new MemoryStream(bytes));var sheet=book.Worksheet(1);
        Assert.Equal(90,sheet.Cell("E10").GetValue<int>());
        Assert.Equal(30,sheet.Cell("F10").GetValue<int>());
        Assert.Equal(XLDataType.DateTime,sheet.Cell("B10").DataType);
        Assert.Contains("00:00",sheet.Cell("A2").GetString());Assert.Contains("23:59",sheet.Cell("A2").GetString());
        Assert.Contains("60",sheet.Cell("A3").GetString());
        Assert.Contains("google.com/maps/search",sheet.Cell("H10").GetHyperlink().ExternalAddress.ToString());
        Assert.Contains("50.45",sheet.Cell("H10").GetString());
        Assert.DoesNotContain(sheet.CellsUsed(),c=>c.HasFormula);
        Assert.Equal("Arial",sheet.Style.Font.FontName);
        Assert.Equal(XLPageOrientation.Landscape,sheet.PageSetup.PageOrientation);
        using var document=SpreadsheetDocument.Open(new MemoryStream(bytes),false);
        Assert.Empty(new OpenXmlValidator().Validate(document));
    }

    [Fact]
    public void EmptyAndMissingCoordinateReportsRemainReadable()
    {
        var a=SpeedingReport.Analyze(Vehicle,[],60);
        var b=SpeedingReport.Analyze(Vehicle with {Id=2},[Point(0,80,null)],60);
        var c=SpeedingReport.Analyze(Vehicle with {Id=3},[Point(0,60)],60);
        using var book=new XLWorkbook(new MemoryStream(SpeedingReport.Excel(new("2026-11-20","2026-11-20",60,[a,b,c]))));
        Assert.Contains("GPS-даних",book.Worksheet(1).Cell("A10").GetString());
        Assert.Equal("Координати відсутні",book.Worksheet(2).Cell("H10").GetString());
        Assert.False(book.Worksheet(2).Cell("H10").HasHyperlink);
        Assert.Contains("не зафіксовано",book.Worksheet(3).Cell("A10").GetString());
    }
}
