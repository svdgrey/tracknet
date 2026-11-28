using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using TrackNet.Api.Monitoring;
using TrackNet.Data;
using Xunit;

namespace TrackNet.Api.Tests;

public sealed class GeozoneStopReportTests
{
    private static readonly DateTime Start=new(2001,12,15);
    private static readonly ReportVehicle Vehicle=new(1,"=1+1","00123",null,null,null);
    private static PositionPoint P(int seconds,decimal x=1,int? speed=0,decimal y=1)=>new(Start.AddSeconds(seconds),1,0,y,x,speed,0,0,0);
    private static HistoryZone Zone(int id=2)=>new(id,"Зона","""{"type":"FeatureCollection","features":[{"type":"Feature","properties":{},"geometry":{"type":"Polygon","coordinates":[[[0,0],[4,0],[4,4],[0,4],[0,0]],[[2,2],[3,2],[3,3],[2,3],[2,2]]]}}]}""");
    private static ZoneStopAnalysis Analyze(PositionPoint[] points,params HistoryZone[] zones)=>GeozoneStopReport.Analyze(Vehicle,points,zones.Length==0?[Zone()]:zones);
    [Fact]
    public void StationaryRunsNeedMoreThanFiveMinutesInsideTheZone()
    {
        Assert.Empty(Analyze([P(0),P(300)]).Rows); Assert.Empty(Analyze([P(0,speed:20),P(360,speed:20)]).Rows);
        Assert.Empty(Analyze([P(0,5),P(360,5)]).Rows);
        var row=Assert.Single(Analyze([P(0,speed:20),P(60),P(420),P(480,speed:20)]).Rows);
        Assert.Equal(420,row.DurationSeconds); Assert.False(row.OpenStart); Assert.False(row.OpenEnd);
        var bounded=Assert.Single(Analyze([P(60),P(420)]).Rows); Assert.True(bounded.OpenStart); Assert.True(bounded.OpenEnd); Assert.Equal(360,bounded.DurationSeconds);
    }
    [Fact]
    public void HolesSplitStopsAndOverlapsAreCountedPerZone()
    {
        var points=new[]{P(0),P(360),P(420,2.5m,y:2.5m),P(480),P(840),P(900,speed:20)};
        var result=Analyze(points,Zone(),Zone(3)); Assert.Equal(4,result.Rows.Length);
        Assert.Equal(new long[]{360,420,360,420},result.Rows.Select(r=>r.DurationSeconds));
        Assert.True(result.Rows[0].OpenEnd); Assert.True(result.Rows[1].OpenStart);
        Assert.Single(Analyze([P(0,0),P(360,0)]).Rows); // Outer boundary is inside.
        Assert.Empty(Analyze([P(0,2.5m,y:2.5m),P(360,2.5m,y:2.5m)]).Rows);
    }
    [Fact]
    public void GapsInvalidAndDuplicateSamplesNeverBecomeParkingTime()
    {
        Assert.Empty(Analyze([P(0),P(901)]).Rows);
        var broken=Analyze([P(0),P(300,speed:null),P(600)]); Assert.Empty(broken.Rows); Assert.Equal(1,broken.Quality.InvalidPoints);
        var duplicate=Analyze([P(0),P(300),P(300,5),P(600)]); Assert.Empty(duplicate.Rows); Assert.Equal(2,duplicate.Quality.InvalidPoints);
        Assert.Empty(Analyze([P(0),P(300) with { Latitude=91 },P(600)]).Rows);
        var midnight=Assert.Single(Analyze([P(86300),P(86700)]).Rows); Assert.Equal(400,midnight.DurationSeconds);
    }
    [Fact]
    public void EmptyInvalidAndMultipartZonesAreHandledWithoutChangingSource()
    {
        var multi=new HistoryZone(4,"multi","""{"type":"FeatureCollection","features":[{"type":"Feature","geometry":{"type":"MultiPolygon","coordinates":[[[[0,0],[4,0],[4,4],[0,4],[0,0]]],[[[10,10],[12,10],[12,12],[10,12],[10,10]]]]}}]}""");
        var result=Analyze([P(0,11,y:11),P(360,11,y:11)],new(2,"empty","{\"type\":\"FeatureCollection\",\"features\":[]}"),new(3,"bad","bad"),multi);
        Assert.Single(result.Rows); Assert.Equal(new[]{2,3},result.SkippedZoneIds);
        using var cancel=new CancellationTokenSource(); cancel.Cancel(); Assert.Throws<OperationCanceledException>(()=>GeozoneStopReport.Analyze(Vehicle,[],[Zone()],cancel.Token));
    }
    [Fact]
    public void ExcelContainsSafeTextLongDurationSummariesAndPrintableSheets()
    {
        var zone=new ReportZone(2,"+Zone"); var row=new ZoneStopRow(Vehicle,zone,Start,Start.AddHours(27),97200,50,30,true,true);
        var report=new ZoneStopReportData("2001-12-15","2001-12-16",[zone],[row],[new(Vehicle,zone,1,97200)],[new(Vehicle,100,0,0)],[]);
        var bytes=GeozoneStopReport.Excel(report); using var book=new XLWorkbook(new MemoryStream(bytes)); Assert.Equal(3,book.Worksheets.Count);
        var sheet=book.Worksheet("Стоянки в геозонах"); Assert.False(sheet.Cell("B7").HasFormula); Assert.Equal("=1+1",sheet.Cell("B7").GetString()); Assert.Equal("00123",sheet.Cell("C7").GetString());
        Assert.Equal(TimeSpan.FromHours(27),sheet.Cell("H7").GetTimeSpan()); Assert.Equal(Start,sheet.Cell("F7").GetDateTime());
        Assert.Equal(TimeSpan.FromHours(27),book.Worksheet("Підсумки").Cell("E8").GetTimeSpan()); Assert.Equal(100,book.Worksheet("Якість GPS").Cell("C7").GetDouble());
        Assert.True(sheet.AutoFilter.IsEnabled); Assert.Equal(6,sheet.SheetView.SplitRow); Assert.Equal(6,sheet.PageSetup.LastRowToRepeatAtTop); Assert.Single(sheet.PageSetup.PrintAreas);
        Assert.Equal(XLPageOrientation.Landscape,sheet.PageSetup.PageOrientation); Assert.Equal(1,sheet.PageSetup.PagesWide);
        using var package=SpreadsheetDocument.Open(new MemoryStream(bytes),false); Assert.Empty(new OpenXmlValidator().Validate(package));
        using var empty=new XLWorkbook(new MemoryStream(GeozoneStopReport.Excel(report with { Rows=[], Totals=[], SkippedZoneIds=[2] })));
        Assert.Equal("Подій за цей період немає.",empty.Worksheet("Стоянки в геозонах").Cell("A7").GetString());
    }
}
