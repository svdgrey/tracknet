using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using TrackNet.Api.Monitoring;
using TrackNet.Data;
using Xunit;
using System.Text.Json;
namespace TrackNet.Api.Tests;
public class LegacyStopReportTests
{
 private static readonly DateTime Day=new(2026,11,20);
 private static readonly ReportVehicle Vehicle=new(135,"Авто","00123","ГАЗ-3307","АВМ","АК №1",Dept:"2 зм.");
 private static PositionPoint P(int second,int speed,int distance=100)=>new(Day.AddSeconds(second),135,0,50.45m,30.52m,speed,0,0,distance);
 [Fact] public void UnreliableNavigationSplitsTripsWithoutInventingStopsOrSpeed()
 {
  var points = new[]{P(0,20),P(60,0),P(120,0) with {Speed=null,Latitude=null,Longitude=null,Distance=0},P(600,20),P(660,0)};
  var result = LegacyStopReport.Analyze(Vehicle,points);
  Assert.Empty(result.Rows);
  Assert.Equal(2,result.Total.Trips);
  Assert.Equal(1,result.Total.InvalidPoints);
  Assert.Equal(120,result.Total.FullTripSeconds);
  Assert.Equal(20,result.Total.MaxSpeed);
  Assert.Equal(2,LegacyTripAlgorithms.Trips(points).Length);
  Assert.DoesNotContain(LegacyTripAlgorithms.Events(Vehicle,points,Day),row=>row.Kind=="stop"&&row.DurationSeconds>0);
 }
 [Fact] public void MatchesExecutedOriginalJavaOnOneHundredTracks()
 {
  using var stream=typeof(LegacyStopReportTests).Assembly.GetManifestResourceStream("TrackNet.Api.Tests.Fixtures.legacy-stop-java.json")!;
  using var reader=new StreamReader(stream);
  using var json=JsonDocument.Parse(reader.ReadToEnd());
  foreach(var sample in json.RootElement.EnumerateArray())
  {
   var points=sample.GetProperty("points").EnumerateArray().Select((p,i)=>P(p[0].GetInt32(),p[1].GetInt32(),p[2].GetInt32()) with {Latitude=50+i/1000m,Longitude=30+i/1000m}).ToArray();
   var actual=LegacyStopReport.Analyze(Vehicle,points);var expected=sample.GetProperty("summary");
   Assert.Equal(expected[0].GetInt32(),actual.Total.Trips);Assert.Equal(expected[1].GetInt64(),actual.Total.TripSeconds);
   Assert.Equal(expected[2].GetInt64(),actual.Total.FullTripSeconds);Assert.Equal(expected[3].GetInt64(),actual.Total.DistanceMeters);
   Assert.Equal(expected[4].GetDouble(),actual.Total.AverageSpeed);Assert.Equal(expected[5].GetInt32(),actual.Total.MaxSpeed);
   var stops=sample.GetProperty("stops").EnumerateArray().ToArray();Assert.Equal(stops.Length,actual.Rows.Length);
   for(var i=0;i<stops.Length;i++){
    var stop=stops[i];Assert.Equal(Day.AddSeconds(stop[0].GetInt64()),actual.Rows[i].Begin);Assert.Equal(Day.AddSeconds(stop[1].GetInt64()),actual.Rows[i].End);
    Assert.Equal(stop[1].GetInt64()-stop[0].GetInt64(),actual.Rows[i].DurationSeconds);
    Assert.Equal(points[stop[2].GetInt32()].Latitude,actual.Rows[i].Latitude);Assert.Equal(points[stop[2].GetInt32()].Longitude,actual.Rows[i].Longitude);
   }
  }
 }
 [Fact] public void MatchesJavaBetweenTripsIncludingLongGpsGapsAndIntegerSpeed()
 {
  var points=new[]{P(0,0),P(360,20),P(420,20),P(480,0),P(2400,0),P(2460,30),P(2520,30),P(2580,0),P(3000,0)};
  var result=LegacyStopReport.Analyze(Vehicle,points);var stop=Assert.Single(result.Rows);
  Assert.Equal(Day.AddSeconds(480),stop.Begin);Assert.Equal(Day.AddSeconds(2460),stop.End);Assert.Equal(1980,stop.DurationSeconds);
  Assert.Equal(2,result.Total.Trips);Assert.Equal(240,result.Total.TripSeconds);Assert.Equal(2220,result.Total.FullTripSeconds);Assert.Equal(900,result.Total.DistanceMeters);Assert.Equal(11d,result.Total.AverageSpeed);Assert.Equal(30,result.Total.MaxSpeed);
 }
 [Fact] public void DoesNotInventInitialFinalOrStationaryOnlyStops()
 {
  Assert.Empty(LegacyStopReport.Analyze(Vehicle,[P(0,0),P(3600,0)]).Rows);
  Assert.Empty(LegacyStopReport.Analyze(Vehicle,[P(0,0),P(600,20),P(660,0),P(3600,0)]).Rows);
  Assert.Empty(LegacyStopReport.Analyze(Vehicle,[]).Rows);
 }
 [Fact] public void ThresholdsAndShortMovesFollowLegacyMergeRules()
 {
  var result=LegacyStopReport.Analyze(Vehicle,[P(0,20),P(30,0),P(600,20),P(660,0),P(960,20),P(1020,0),P(1321,20),P(1350,0),P(1400,30),P(1460,0)]);
  var stop=Assert.Single(result.Rows);Assert.Equal(Day.AddSeconds(1020),stop.Begin);Assert.Equal(Day.AddSeconds(1400),stop.End);
 }
 [Fact] public void WorkbookKeepsLegacySummaryAndAddressColumnsAndAddsGoogleLink()
 {
  var result=LegacyStopReport.Analyze(Vehicle,[P(0,20),P(60,0),P(600,20),P(660,0)]);
  var report=new TripReportData("2026-11-20","2026-11-20",[result.Rows[0] with {City="Київ",Road="=unsafe",HouseNumber="001"}],[result.Total],"stops");
  var bytes=TripReport.Excel(report);using var book=new XLWorkbook(new MemoryStream(bytes));var sheet=Assert.Single(book.Worksheets);
  Assert.Equal("Звіт по зупинкам",sheet.Cell("B1").GetString());Assert.Contains("00:00 20.11.2026 по  23:59 20.11.2026",sheet.Cell("B2").GetString());
  Assert.Equal("00123",sheet.Cell("E5").GetString());Assert.Equal("2 зм.",sheet.Cell("K5").GetString());Assert.Equal("Київ",sheet.Cell("H9").GetString());Assert.Equal("=unsafe",sheet.Cell("J9").GetString());Assert.False(sheet.Cell("J9").HasFormula);
  Assert.Equal("001",sheet.Cell("M9").GetString());Assert.Equal("Координати",sheet.Cell("N7").GetString());Assert.Equal("Тривалість",sheet.Cell("R7").GetString());
  Assert.Equal("50.45, 30.52",sheet.Cell("N9").GetString());Assert.Equal("https://www.google.com/maps/search/?api=1&query=50.45%2C%2030.52",sheet.Cell("N9").GetHyperlink().ExternalAddress.OriginalString);
  Assert.Equal(12,sheet.Cell("B1").Style.Font.FontSize);Assert.Equal(8,sheet.Cell("B3").Style.Font.FontSize);Assert.Equal(17,sheet.Row(1).Height);Assert.Equal(20,sheet.Row(5).Height);
  Assert.Contains(sheet.MergedRanges,r=>r.RangeAddress.ToString()=="B3:D4");Assert.Contains(sheet.MergedRanges,r=>r.RangeAddress.ToString()=="N7:Q8");
  Assert.Equal(XLPageOrientation.Landscape,sheet.PageSetup.PageOrientation);Assert.Equal(1,sheet.PageSetup.PagesWide);Assert.Single(sheet.PageSetup.PrintAreas);
  using var package=SpreadsheetDocument.Open(new MemoryStream(bytes),false);Assert.Empty(new OpenXmlValidator().Validate(package));
  var columns=package.WorkbookPart!.WorksheetParts.Single().Worksheet.Descendants<DocumentFormat.OpenXml.Spreadsheet.Column>().ToArray();
  Assert.Equal(3010/256d,columns.Single(c=>c.Min!.Value<=4&&c.Max!.Value>=4).Width!.Value);
  Assert.Equal(43/256d,columns.Single(c=>c.Min!.Value==2).Width!.Value);
 }
 [Fact] public void EmptyReportStillIdentifiesVehicleAndHasHeadersWithoutExtraNotes()
 {
  var result=LegacyStopReport.Analyze(Vehicle,[]);var bytes=TripReport.Excel(new("2026-11-20","2026-11-20",[],[result.Total],"stops"));
  using var book=new XLWorkbook(new MemoryStream(bytes));var sheet=Assert.Single(book.Worksheets);Assert.Equal("ГАЗ-3307",sheet.Cell("B5").GetString());Assert.Equal("0",sheet.Cell("S5").GetString());Assert.StartsWith("Звіт сформований:",sheet.Cell("C9").GetString());
 }
}
