using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using System.Text.Json;
using TrackNet.Api.Monitoring;
using TrackNet.Data;
using Xunit;
namespace TrackNet.Api.Tests;

public class LegacyReportTests
{
    private static readonly DateTime Day=new(2026,11,28);
    private static readonly ReportVehicle Vehicle=new(135,"Авто","00123","=Марка","Тип","Колона","08:00-17:00","Зміна","Район");
    private static PositionPoint P(int seconds,int speed,int distance=100)=>new(Day.AddSeconds(seconds),135,0,50.45m,30.52m,speed,0,0,distance);
    [Fact] public void CombinedAndSummaryMatchOriginalJavaOnOneHundredTracks()
    {
        using var stream=typeof(LegacyReportTests).Assembly.GetManifestResourceStream("TrackNet.Api.Tests.Fixtures.legacy-stop-java.json")!;
        using var reader=new StreamReader(stream);using var json=JsonDocument.Parse(reader.ReadToEnd());
        foreach(var sample in json.RootElement.EnumerateArray()){
            var points=sample.GetProperty("points").EnumerateArray().Select((p,i)=>P(p[0].GetInt32(),p[1].GetInt32(),p[2].GetInt32()) with {Latitude=50+i/1000m}).ToArray();
            var expected=sample.GetProperty("trips").EnumerateArray().ToArray();var rows=LegacyTripAlgorithms.Events(Vehicle,points,Day);
            Assert.Equal(expected.Length*2,rows.Length);
            for(var i=0;i<expected.Length;i++){
                var e=expected[i];var stop=rows[2*i];var trip=rows[2*i+1];
                Assert.Equal(i==0?Day:Day.AddSeconds(expected[i-1][1].GetInt64()),stop.Begin);
                Assert.Equal(Day.AddSeconds(e[0].GetInt64()),stop.End);Assert.Equal(points[e[4].GetInt32()].Latitude,stop.Latitude);
                Assert.Equal(stop.End,trip.Begin);Assert.Equal(Day.AddSeconds(e[1].GetInt64()),trip.End);
                Assert.Equal(e[2].GetInt64(),trip.DistanceMeters);Assert.Equal(e[3].GetInt32(),trip.AverageSpeed);
            }
            var summary=LegacyTripAlgorithms.Summary(Vehicle,points,Day,Day.AddDays(1),false);
            Assert.Equal(sample.GetProperty("summary")[3].GetInt64(),summary.DistanceMeters);
            Assert.Equal(expected.Length==0?(DateTime?)null:Day.AddSeconds(expected[0][0].GetInt64()),summary.Begin);
            Assert.Equal(expected.Length==0?(DateTime?)null:Day.AddSeconds(expected[^1][1].GetInt64()),summary.End);
        }
    }
    [Theory]
    [InlineData(null,0,0)] [InlineData("broken",0,0)] [InlineData("08:00-17:00",8,17)]
    [InlineData("20:00-08:00",20,8)] [InlineData("08:00-08:00+1",8,32)]
    public void WorkScheduleUsesLegacyExplicitDaySuffix(string? schedule,int from,int through)=>
        Assert.Equal((Day.AddHours(from),Day.AddHours(through)),LegacyTripAlgorithms.WorkWindow(Day,schedule));
    [Fact] public void DailyUsesSpeedAboveZeroAndRawDistanceInsteadOfLegendTrips()
    {
        var points=new[]{P(0,0),P(1,1),P(2,4),P(3,0)};
        var daily=LegacyTripAlgorithms.Summary(Vehicle,points,Day,Day.AddDays(1),true);
        Assert.Equal(Day.AddSeconds(1),daily.Begin);Assert.Equal(Day.AddSeconds(2),daily.End);Assert.Equal(200,daily.DistanceMeters);
        var summary=LegacyTripAlgorithms.Summary(Vehicle,points,Day,Day.AddDays(1),false);
        Assert.Null(summary.Begin);Assert.Equal(400,summary.DistanceMeters);
    }
    public static IEnumerable<object[]> Kinds()=>new[]{"combined","stops","daily","summary","geozones","geozone-stops","module-state"}.Select(k=>new object[]{k});
    internal static byte[] Example(string kind,bool empty=false)
    {
        var point=P(0,20);var total=LegacyStopReport.Analyze(Vehicle,[point,P(60,0),P(600,20),P(660,0)]).Total;
        var tripRows=empty?[]:new[]{new TripReportRow(Vehicle,"stop",Day,Day.AddHours(27),97200,0,50.45m,30.52m,false,false,City:"Київ",Road:"=Вулиця",HouseNumber:"001"),new TripReportRow(Vehicle,"trip",Day.AddHours(27),Day.AddHours(28),3600,12345,50.45m,30.52m,false,false,AverageSpeed:20)};
        var summary=new TripSummaryRow(Vehicle,Day,Day.AddDays(1),empty?null:Day,empty?null:Day.AddHours(1),"=Адреса початку","Адреса кінця",12345,empty?null:50.45m,empty?null:30.52m,empty?null:50.46m,empty?null:30.53m,"Київ","=Вулиця","001","Київ","Інша","002");
        var zone=new ReportZone(2,"=Зона");
        return kind switch {
            "geozones"=>GeozoneReport.Excel(new("2026-11-28","2026-11-28",[zone],[],[],empty?[]:[new(Vehicle,new(2,zone.Name,"enter",Day,null,50,30))])),
            "geozone-stops"=>GeozoneStopReport.Excel(new("2026-11-28","2026-11-28",[zone],empty?[]:[new(Vehicle,zone,Day,Day.AddHours(27),97200,50,30,false,false)],[],[],[])),
            "module-state"=>ModuleStateReport.Excel(new(Day,empty?[]:[new(Vehicle,new(135,1,"001","00123"),Day,97200,"нет связи",20,7,50,30,42,12,[],"=Адреса","=Місце",50.45m,30.52m)],[])),
            _=>TripReport.Excel(new("2026-11-28","2026-11-28",tripRows,[total],kind,[summary]))
        };
    }
    [Theory] [MemberData(nameof(Kinds))]
    public void EveryWorkbookKeepsLegacyPrintLayoutSafeTextAndCoordinates(string kind)
    {
        foreach(var empty in new[]{false,true}){
            var bytes=Example(kind,empty);using var book=new XLWorkbook(new MemoryStream(bytes));var sheet=Assert.Single(book.Worksheets);
            using var document=SpreadsheetDocument.Open(new MemoryStream(bytes),false);Assert.Empty(new OpenXmlValidator().Validate(document));
            Assert.Equal("Arial",sheet.Style.Font.FontName);Assert.Equal(XLPageOrientation.Landscape,sheet.PageSetup.PageOrientation);
            Assert.Equal(kind=="module-state"?XLPaperSize.A3Paper:XLPaperSize.A4Paper,sheet.PageSetup.PaperSize);Assert.Equal(1,sheet.PageSetup.PagesWide);Assert.Single(sheet.PageSetup.PrintAreas);
            Assert.DoesNotContain(sheet.CellsUsed(),c=>c.HasFormula);
            Assert.Contains(sheet.CellsUsed(),c=>c.GetString().StartsWith("Звіт сформований:"));
            Assert.DoesNotContain(sheet.CellsUsed(),c=>c.GetString().Contains("Пропуски понад")||c.GetString()=="Підсумки");
            var hasAddress=kind is not ("geozones" or "geozone-stops");
            Assert.Equal(hasAddress,sheet.CellsUsed().Any(c=>c.GetString()=="Координати"));
            var links=sheet.CellsUsed().Where(c=>c.HasHyperlink).ToArray();
            Assert.Equal(empty?0:kind is "daily" or "summary"?2:hasAddress?1:0,links.Length);
            foreach(var link in links)Assert.StartsWith("https://www.google.com/maps/search/?api=1&query=",link.GetHyperlink().ExternalAddress.OriginalString);
            if(!empty){Assert.Contains(sheet.CellsUsed(),c=>c.GetString()=="00123");Assert.Contains(sheet.CellsUsed(),c=>c.GetString()=="=Марка");}
        }
    }
}
