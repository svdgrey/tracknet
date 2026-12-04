using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using TrackNet.Api.Monitoring;
using TrackNet.Api.Users;
using TrackNet.Data;
using Xunit;

namespace TrackNet.Api.Tests;

public sealed class TripSummaryTests
{
    private static readonly DateTime Day = new(2001, 12, 15);
    [Theory]
    [InlineData(null, 0, 24)]
    [InlineData("08:00-17:00", 8, 17)]
    [InlineData("20:00-08:00", 20, 32)]
    [InlineData("08:00-08:00+1", 8, 32)]
    [InlineData("08:00-08:00+2", 8, 56)]
    public void WorkWindowPreservesOvernightSchedules(string? schedule, int from, int until)
    {
        Assert.Equal((Day.AddHours(from), Day.AddHours(until)), TripSummary.Window(Day, schedule));
    }
    [Theory]
    [InlineData("invalid")]
    [InlineData("25:00-12:00")]
    [InlineData("08:00-08:00")]
    [InlineData("08:00-08:00+99")]
    [InlineData("08:00-08:00+-1")]
    public void InvalidSchedulesDoNotSilentlyChangeTheReport(string schedule) => Assert.Equal(422, Assert.Throws<ManagementException>(() => TripSummary.Window(Day, schedule)).Status);
    [Fact]
    public void SummaryRetainsVehiclesWithoutTripsAndExportsTypedCells()
    {
        foreach(var kind in new[]{"daily","summary"}){
            using var book=new XLWorkbook(new MemoryStream(LegacyReportTests.Example(kind,true)));
            var sheet=Assert.Single(book.Worksheets);
            Assert.Contains(sheet.CellsUsed(),c=>c.GetString()=="00123");
            Assert.DoesNotContain(sheet.CellsUsed(),c=>c.HasFormula||c.HasHyperlink);
            Assert.Equal(2,sheet.CellsUsed().Count(c=>c.GetString()=="Координати"));
        }
    }
}
