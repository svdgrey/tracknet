using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using TrackNet.Api.Monitoring;
using TrackNet.Data;
using Xunit;

namespace TrackNet.Api.Tests;

public sealed class TripReportTests
{
    private static readonly DateTime Start = new(2001, 12, 15);
    private static readonly ReportVehicle Vehicle = new(1,"=1+1","00123",null,null,null);
    private static PositionPoint P(int seconds, int? speed) => new(Start.AddSeconds(seconds),1,0,50,30,speed,0,0,100);
    private static TripReportRow[] Rows(params PositionPoint[] points) => TripReport.Analyze(Vehicle, HistoryReader.Analyze(points));
    [Fact]
    public void TripsMatchHistoryAndShortStopsAreNotCountedTwice()
    {
        var data = HistoryReader.Analyze([P(0,20),P(60,20),P(120,0),P(180,20),P(240,20),P(300,0),P(660,20),P(720,0)]);
        var rows = TripReport.Analyze(Vehicle,data);
        Assert.Equal(2, rows.Count(r => r.Kind == "trip")); var stop = Assert.Single(rows, r => r.Kind == "stop");
        Assert.Equal(360,stop.DurationSeconds); Assert.False(stop.OpenStart); Assert.False(stop.OpenEnd);
        Assert.Equal(data.DistanceMeters,rows.Sum(r => r.DistanceMeters)); Assert.Equal(600,data.DistanceMeters);
        Assert.Equal(360,rows.Where(r => r.Kind == "trip").Sum(r => r.DurationSeconds));
    }
    [Fact]
    public void InitialAndFinalStopsRemainBoundedByObservedPoints()
    {
        var stop = Assert.Single(Rows(P(60,0),P(420,0)));
        Assert.True(stop.OpenStart); Assert.True(stop.OpenEnd); Assert.Equal(Start.AddSeconds(60),stop.Begin); Assert.Equal(360,stop.DurationSeconds);
        Assert.Empty(Rows(P(0,0),P(300,0))); // Exactly five minutes is still a short stop.
        Assert.Empty(Rows(P(0,0))); Assert.Empty(Rows(P(0,20),P(30,0)));
    }
    [Fact]
    public void MissingDataIsNotAStopAndStopsCanCrossMidnight()
    {
        Assert.Empty(Rows(P(0,0),P(901,0)));
        Assert.Empty(Rows(P(0,0),P(300,null),P(600,0)));
        Assert.Empty(Rows(P(0,0),P(300,0) with { Latitude=91 },P(600,0)));
        var stop = Assert.Single(Rows(P(86300,0),P(86700,0)));
        Assert.Equal(400,stop.DurationSeconds); Assert.NotEqual(stop.Begin.Date,stop.End.Date);
    }
    [Fact]
    public void ExcelPreservesLongDurationsDatesTextAndPrintConfiguration()
    {
        var row = new TripReportRow(Vehicle,"stop",Start,Start.AddHours(27),97200,0,50,30,true,true);
        var report = new TripReportData("2001-12-15","2001-12-16",[row],[new(Vehicle,0,1,0,97200,0,100,0,0)]);
        var bytes = TripReport.Excel(report);
        using var book = new XLWorkbook(new MemoryStream(bytes));
        Assert.Equal(3,book.Worksheets.Count); var sheet = book.Worksheet("Стоянки");
        Assert.False(sheet.Cell("A7").HasFormula); Assert.Equal("=1+1",sheet.Cell("A7").GetString()); Assert.Equal("00123",sheet.Cell("B7").GetString());
        Assert.Equal(Start,sheet.Cell("E7").GetDateTime()); Assert.Equal(TimeSpan.FromHours(27),sheet.Cell("G7").GetTimeSpan()); Assert.Equal("[h]:mm:ss",sheet.Cell("G7").Style.NumberFormat.Format);
        Assert.Equal(TimeSpan.FromHours(27),book.Worksheet("Підсумки").Cell("F8").GetTimeSpan());
        Assert.True(sheet.AutoFilter.IsEnabled); Assert.Equal(6,sheet.SheetView.SplitRow); Assert.Equal(6,sheet.PageSetup.LastRowToRepeatAtTop);
        Assert.Equal(XLPageOrientation.Landscape,sheet.PageSetup.PageOrientation); Assert.Equal(1,sheet.PageSetup.PagesWide); Assert.Single(sheet.PageSetup.PrintAreas);
        Assert.Equal("Подій за цей період немає.",book.Worksheet("Поїздки").Cell("A7").GetString());
        using var package = SpreadsheetDocument.Open(new MemoryStream(bytes),false); Assert.Empty(new OpenXmlValidator().Validate(package));
    }
}
