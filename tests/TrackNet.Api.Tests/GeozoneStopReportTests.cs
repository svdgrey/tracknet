using ClosedXML.Excel;
using TrackNet.Api.Monitoring;
using TrackNet.Api.Users;
using TrackNet.Data;
using Xunit;
namespace TrackNet.Api.Tests;
public sealed class GeozoneStopReportTests
{
    private static readonly DateTime Day=new(2026,11,28);
    private static readonly ReportVehicle Vehicle=new(1,"Авто","00123",null,null,null);
    private static PositionPoint P(int seconds,int speed=0,decimal x=1)=>new(Day.AddSeconds(seconds),1,0,1,x,speed,0,0,100);
    private static HistoryZone Zone(int id=2)=>new(id,"Зона","""{"type":"FeatureCollection","features":[{"type":"Feature","geometry":{"type":"Polygon","coordinates":[[[0,0],[4,0],[4,4],[0,4],[0,0]]]}}]}""");
    [Fact] public void OnlyStopsBetweenAcceptedTripsBelongToTheReport()
    {
        Assert.Empty(GeozoneStopReport.Analyze(Vehicle,[P(0),P(3600)],[Zone()]).Rows);
        Assert.Empty(GeozoneStopReport.Analyze(Vehicle,[P(0,20),P(30),P(600,20),P(660)],[Zone()]).Rows);
        var stop=Assert.Single(GeozoneStopReport.Analyze(Vehicle,[P(0,20),P(60),P(600,20),P(660)],[Zone()]).Rows);
        Assert.Equal(Day.AddSeconds(60),stop.Begin);Assert.Equal(Day.AddSeconds(600),stop.End);Assert.Equal(540,stop.DurationSeconds);
        Assert.False(stop.OpenStart);Assert.False(stop.OpenEnd);
    }
    [Fact] public void PreviousTripEndDecidesZoneEvenWithLongGapsOrIntermediatePointsOutside()
    {
        var points=new[]{P(0,20),P(60),P(600,0,9),P(3600,20,9),P(3660,0,9)};
        var result=GeozoneStopReport.Analyze(Vehicle,points,[Zone(),Zone(3)]);
        Assert.Equal(2,result.Rows.Length);Assert.All(result.Rows,s=>Assert.Equal(3540,s.DurationSeconds));
        Assert.Equal(0,result.Quality.Gaps);
        points[1]=P(60,0,9);Assert.Empty(GeozoneStopReport.Analyze(Vehicle,points,[Zone()]).Rows);
    }
    [Fact] public void ZoneEventsMatchLegacyTransitionsWithoutInventingInitialEntry()
    {
        var events=GeozoneHistoryReader.LegacyEvents([P(0),P(3600,0,9),P(7200)],[Zone()]);
        Assert.Equal(new[]{"exit","enter"},events.Select(e=>e.Kind));
        Assert.Equal(Day.AddHours(1),events[0].Time);Assert.Equal(Day.AddHours(2),events[1].Time);
        Assert.Empty(GeozoneHistoryReader.LegacyEvents([P(0),P(60)],[Zone()]));
    }
    [Fact] public void InvalidDataFailsExplicitlyAndCancellationIsPreserved()
    {
        Assert.Throws<ManagementException>(()=>GeozoneStopReport.Analyze(Vehicle,[],[new(1,"Bad","bad")]));
        using var cts=new CancellationTokenSource();cts.Cancel();
        Assert.Throws<OperationCanceledException>(()=>GeozoneStopReport.Analyze(Vehicle,[],[Zone()],cts.Token));
    }
    [Fact] public void UnreliableGpsBreaksStopsAndPreservesKnownSegments()
    {
        var invalid = P(300) with { Speed=null, Latitude=null, Longitude=null };
        var empty = GeozoneStopReport.Analyze(Vehicle,[invalid],[Zone()]);
        Assert.Empty(empty.Rows);
        Assert.Equal(1,empty.Quality.InvalidPoints);
        var result = GeozoneStopReport.Analyze(Vehicle,
            [P(0,20),P(60),invalid,P(600,20),P(660),P(1200,20),P(1260)],[Zone()]);
        var stop = Assert.Single(result.Rows);
        Assert.Equal(Day.AddSeconds(660),stop.Begin);
        Assert.Equal(Day.AddSeconds(1200),stop.End);
        Assert.Equal(1,result.Quality.InvalidPoints);
        Assert.Equal(1,result.Quality.Gaps);
    }
    [Fact] public void ExcelUsesOldStopColumnsWithoutAddingAnAddressThatNeverExisted()
    {
        using var book=new XLWorkbook(new MemoryStream(LegacyReportTests.Example("geozone-stops")));
        var sheet=Assert.Single(book.Worksheets);Assert.Contains(sheet.CellsUsed(),c=>c.GetString()=="27 ч");
        Assert.Contains(sheet.CellsUsed(),c=>c.GetString()=="=Зона"&&!c.HasFormula);
        Assert.DoesNotContain(sheet.CellsUsed(),c=>c.GetString()=="Координати");
    }
}
