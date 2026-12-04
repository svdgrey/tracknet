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
        Assert.Equal("20 км/ч",Row(Point(959)).Status);Assert.Equal("нет связи",Row(Point(960)).Status);
        Assert.Equal("стоит",Row(Point(36059,5)).Status);Assert.Equal("нет связи",Row(Point(36060,5)).Status);
        Assert.Equal(900,Row(Point(900)).AgeSeconds);
    }
    [Fact]
    public void MissingAmbiguousAndInvalidMessagesAreExplicit()
    {
        Assert.Equal("Нет данных",Row(null).Status);Assert.Null(Row(null).AgeSeconds);
        Assert.Equal("Нет данных",Row(Point(0,null)).Status);
        // Java status is determined by speed and age; coordinates only govern the address.
        Assert.Equal("20 км/ч",Row(Point(0) with {Latitude=91}).Status);
    }
    [Theory]
    [InlineData("2001-12-15T12:00Z")][InlineData("2001-02-30T12:00")][InlineData("2001-12-15")]
    public void AmbiguousTimeFormatsAreRejected(string time)=>Assert.Equal(400,Assert.Throws<ManagementException>(()=>ModuleStateReport.ParseTime(time)).Status);
    [Fact]
    public void ExcelHasTypedAgeSafeIdentifiersAndPrintSettings()
    {
        using var book=new XLWorkbook(new MemoryStream(LegacyReportTests.Example("module-state")));
        var sheet=Assert.Single(book.Worksheets);
        Assert.Contains(sheet.CellsUsed(),c=>c.GetString()=="1.03:00");
        Assert.Contains(sheet.CellsUsed(),c=>c.DataType==XLDataType.Number&&Math.Abs(c.GetDouble()-4.2)<0.0001);
        Assert.Contains(sheet.CellsUsed(),c=>c.DataType==XLDataType.Number&&c.GetDouble()==12);
        Assert.Contains(sheet.CellsUsed(),c=>c.GetString()=="Район");
    }
}
