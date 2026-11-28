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
        var vehicle = new ReportVehicle(1, "=name", "00123", null, null, "A", "08:00-08:00+1", "B");
        var empty = TripSummary.Analyze(vehicle, HistoryReader.Analyze([]), Day, Day.AddDays(1));
        Assert.Null(empty.Begin); Assert.Null(empty.End); Assert.Equal(0, empty.DistanceMeters);
        PositionPoint P(int seconds) => new(Day.AddSeconds(seconds), 1, 0, 0, 0, 20, 0, 5, 100);
        var data = HistoryReader.Analyze([P(0), P(60), P(120)]);
        var row = TripSummary.Analyze(vehicle, data, Day, Day.AddDays(1));
        Assert.Equal(Day, row.Begin); Assert.Equal(Day.AddMinutes(2), row.End); Assert.Equal(200, row.DistanceMeters); Assert.Equal("0, 0", row.BeginLocation);
        foreach (var view in new[] { "daily", "summary", "stops" })
        {
            var report = new TripReportData("2001-12-15", "2001-12-15", [], [new(vehicle, 1, 0, 120, 0, 200, 3, 0, 0)], view, [row, empty]);
            var bytes = TripReport.Excel(report);
            using var document = SpreadsheetDocument.Open(new MemoryStream(bytes), false);
            Assert.Empty(new OpenXmlValidator().Validate(document));
            using var book = new XLWorkbook(new MemoryStream(bytes));
            Assert.False(book.Worksheets.Contains("Поїздки"));
            if (view == "stops") { Assert.True(book.Worksheets.Contains("Стоянки")); continue; }
            var sheet = book.Worksheet("Зведення");
            Assert.Equal("=name", sheet.Cell(7, 1).GetString()); Assert.False(sheet.Cell(7, 1).HasFormula);
            Assert.Equal("00123", sheet.Cell(7, 2).GetString()); Assert.Equal(Day, sheet.Cell(7, 7).GetDateTime());
            Assert.Equal(.2, sheet.Cell(7, 11).GetDouble()); Assert.Equal("Невідомо", sheet.Cell(8, 7).GetString());
            Assert.Equal(XLPageOrientation.Landscape, sheet.PageSetup.PageOrientation);
        }
    }
}
