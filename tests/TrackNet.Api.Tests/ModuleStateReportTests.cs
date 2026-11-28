using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using TrackNet.Api.Monitoring;
using TrackNet.Api.Users;
using TrackNet.Data;
using Xunit;

namespace TrackNet.Api.Tests;
public sealed class ModuleStateReportTests
{
    private static readonly DateTime At=new(2001,12,15,12,0,0);
    private static readonly ReportVehicle Vehicle=new(1,"=1+1","00123",null,null,null);
    private static readonly CurrentModule Module=new(1,2,"001","001234567890123");
    private static TelemetryPoint Point(int age,int? speed=20)=>new(At.AddSeconds(-age),0,0,speed,7,4200,12000);
    private static ModuleStateRow Row(TelemetryPoint? p,bool ambiguous=false)=>ModuleStateReport.Describe(Vehicle,Module,new(p,ambiguous),At);
    [Fact]
    public void AgeAndThresholdsAreRelativeToSelectedTime()
    {
        Assert.Equal("Рух (останні дані)",Row(Point(900)).Status); Assert.Equal("Застарілі GPS-дані",Row(Point(901)).Status);
        Assert.Equal("Стоїть (останні дані)",Row(Point(36000,5)).Status); Assert.Equal("Застарілі GPS-дані",Row(Point(36001,5)).Status);
        Assert.Equal(900,Row(Point(900)).AgeSeconds); Assert.Equal(0,Row(Point(0)).Latitude);
    }
    [Fact]
    public void MissingAmbiguousAndInvalidMessagesAreExplicit()
    {
        Assert.Equal("Немає GPS-даних",Row(null).Status); Assert.Null(Row(null).AgeSeconds);
        var duplicate=Row(Point(0),true); Assert.Equal("Неоднозначні GPS-дані",duplicate.Status); Assert.Null(duplicate.Latitude); Assert.Null(duplicate.Battery); Assert.Null(duplicate.Speed);
        Assert.Equal("Некоректні координати",Row(Point(0) with { Latitude=91 }).Status);
        Assert.Equal("Швидкість невідома",Row(Point(0,null)).Status); Assert.Equal("Некоректний час",Row(Point(-1)).Status);
    }
    [Theory]
    [InlineData("2001-12-15T12:00Z")][InlineData("2001-02-30T12:00")][InlineData("2001-12-15")]
    public void AmbiguousTimeFormatsAreRejected(string time)=>Assert.Equal(400,Assert.Throws<ManagementException>(()=>ModuleStateReport.ParseTime(time)).Status);
    [Fact]
    public void ExcelHasTypedAgeSafeIdentifiersAndPrintSettings()
    {
        Assert.Equal(DateTimeKind.Unspecified,ModuleStateReport.ParseTime("2001-12-15T12:00").Kind);
        var bytes=ModuleStateReport.Excel(new(At,[Row(Point(97200)),Row(null) with { Vehicle=Vehicle with { Id=3 } }],[]));
        using var book=new XLWorkbook(new MemoryStream(bytes)); var sheet=book.Worksheet(1);
        Assert.False(sheet.Cell("A7").HasFormula); Assert.Contains("00123",sheet.Cell("A7").GetString()); Assert.Contains("001234567890123",sheet.Cell("B7").GetString());
        Assert.Equal(TimeSpan.FromHours(27),sheet.Cell("D7").GetTimeSpan()); Assert.Equal(12000,sheet.Cell("J7").GetDouble()); Assert.Equal(4200,sheet.Cell("K7").GetDouble());
        Assert.Equal("Немає даних",sheet.Cell("D8").GetString()); Assert.Equal(At.AddSeconds(-97200),sheet.Cell("C7").GetDateTime());
        Assert.True(sheet.AutoFilter.IsEnabled); Assert.Equal(6,sheet.SheetView.SplitRow); Assert.Equal(6,sheet.PageSetup.LastRowToRepeatAtTop); Assert.Single(sheet.PageSetup.PrintAreas); Assert.Equal(1,sheet.PageSetup.PagesWide);
        using var package=SpreadsheetDocument.Open(new MemoryStream(bytes),false); Assert.Empty(new OpenXmlValidator().Validate(package));
    }
}
