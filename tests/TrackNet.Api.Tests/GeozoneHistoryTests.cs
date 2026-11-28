using TrackNet.Api.Monitoring;
using TrackNet.Data;
using Xunit;

namespace TrackNet.Api.Tests;

public sealed class GeozoneHistoryTests
{
    private static readonly DateTime Start = new(2001, 12, 15);
    private static PositionPoint P(int seconds, decimal x, decimal y = 1) => new(Start.AddSeconds(seconds), 1, 0, y, x, null, null, null, 0);
    private static HistoryZone Zone(int id = 1) => new(id, "Zone", """{"type":"FeatureCollection","features":[{"type":"Feature","properties":{},"geometry":{"type":"Polygon","coordinates":[[[0,0],[4,0],[4,4],[0,4],[0,0]],[[2,2],[3,2],[3,3],[2,3],[2,2]]]}}]}""");
    private static ZoneHistoryResult Read(PositionPoint[] points, params HistoryZone[] zones) => GeozoneHistoryReader.Analyze(points, zones.Length == 0 ? [Zone()] : zones, Start, Start.AddDays(1));
    [Fact]
    public void ChangesUseAdjacentSamplesAndPreviousDayWithoutInventingEntryAtPeriodStart()
    {
        var result = Read([P(-60, -1), P(0, 1), P(60, 2), P(120, 5)]);
        Assert.Equal(new[] { "enter", "exit" }, result.Events.Select(e => e.Kind));
        Assert.Equal(Start.AddSeconds(-60), result.Events[0].PreviousTime);
        Assert.Equal(3, result.PointCount);
        Assert.Equal("observedInside", Assert.Single(Read([P(-60, 1), P(0, 1), P(60, 1)]).Events).Kind);
        Assert.Equal("observedInside", Assert.Single(Read([P(0, 1)]).Events).Kind);
        Assert.Empty(Read([P(0, -1), P(60, 5)]).Events); // No inference of a transit between two outside samples.
    }
    [Fact]
    public void HolesBoundariesAndOverlappingZonesAreHandledIndependently()
    {
        var result = Read([P(0, -1), P(60, 0), P(120, 2.5m, 2.5m), P(180, 3.5m, 2.5m)], Zone(), Zone(2));
        Assert.Equal(new[] { "enter", "enter", "exit", "exit", "enter", "enter" }, result.Events.Select(e => e.Kind));
        Assert.Equal(2, result.ZoneCount);
    }
    [Fact]
    public void GapsInvalidCoordinatesAndDuplicateTimesResetUnknownState()
    {
        var result = Read([P(0, -1), P(901, 1), P(902, 1) with { Latitude = null }, P(903, 5), P(904, 1), P(904, 5), P(905, 1), P(906, 5)]);
        Assert.Equal(new[] { "observedInside", "observedInside", "exit" }, result.Events.Select(e => e.Kind));
        Assert.Equal(1, result.GapCount); Assert.Equal(3, result.InvalidPointCount);
        Assert.Single(Read([P(0, -1), P(900, 1)]).Events, e => e.Kind == "enter");
    }
    [Fact]
    public void EmptyAndInvalidZonesAreReportedAndEndBoundaryIsExclusive()
    {
        var result = Read([P(0, -1), P(86400, 1)], Zone(), new(2, "empty", "{\"type\":\"FeatureCollection\",\"features\":[]}"), new(3, "bad", "bad"));
        Assert.Empty(result.Events); Assert.Equal(1, result.PointCount); Assert.Equal(new[] { 2, 3 }, result.SkippedZoneIds);
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => GeozoneHistoryReader.Analyze([P(0, 1)], [Zone()], Start, Start.AddDays(1), cancel.Token));
    }
}
