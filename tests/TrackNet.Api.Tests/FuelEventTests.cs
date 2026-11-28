using TrackNet.Api.Monitoring;
using TrackNet.Api.Users;
using Xunit;

namespace TrackNet.Api.Tests;

public sealed class FuelEventTests
{
    private static readonly DateTime Start=new(2024,1,1);
    private static FuelHistoryPoint[] Points(params decimal?[] levels)=>levels.Select((v,i)=>new FuelHistoryPoint(Start.AddMinutes(i),v,v.HasValue?"ok":"missing")).ToArray();
    [Fact]
    public void DetectsSustainedRiseAndFallOnceEach()
    {
        var events=FuelEvents.Detect(Points(10,10,10,60,60,60,60,60,60,20,20,20));
        Assert.Equal(2,events.Length); Assert.Equal("refuel",events[0].Kind);Assert.Equal(50,events[0].Litres);
        Assert.Equal(Start.AddMinutes(2),events[0].Begin);Assert.Equal(Start.AddMinutes(3),events[0].End);Assert.Equal(Start.AddMinutes(5),events[0].ConfirmedAt);
        Assert.Equal("drain",events[1].Kind);Assert.Equal(40,events[1].Litres);
    }
    [Fact]
    public void RejectsSpikesSmallNoiseGradualConsumptionAndIncompleteWindows()
    {
        Assert.Empty(FuelEvents.Detect(Points(10,10,10,80,10,10,10)));
        Assert.Empty(FuelEvents.Detect(Points(10,10.5m,10,11,10,10)));
        Assert.Empty(FuelEvents.Detect(Points(10,10,50,50,50)));
        Assert.Empty(FuelEvents.Detect(Points(10,10,10,50,50)));
        Assert.Empty(FuelEvents.Detect(Enumerable.Range(0,100).Select(i=>new FuelHistoryPoint(Start.AddMinutes(i),100-i*.2m,"ok")).ToArray()));
    }
    [Fact]
    public void DoesNotBridgeMissingInvalidOrWidelySeparatedData()
    {
        Assert.Empty(FuelEvents.Detect(Points(10,10,10,null,60,60,60)));
        var invalid=Points(10,10,10,40,60,60,60);invalid[3]=invalid[3] with{Status="invalid"};Assert.Empty(FuelEvents.Detect(invalid));
        var gap=Points(10,10,10,60,60,60);for(var i=3;i<gap.Length;i++)gap[i]=gap[i] with{Time=gap[i].Time.AddHours(1)};
        Assert.Empty(FuelEvents.Detect(gap));
    }
    [Fact]
    public void ThresholdIsInclusiveAndCanBeChanged()
    {
        var points=Points(0,0,0,20,20,20);
        Assert.Single(FuelEvents.Detect(points,20)); Assert.Empty(FuelEvents.Detect(points,21));
        Assert.Equal(20,Assert.Single(FuelEvents.Detect(Points(20,20,20,0,0,0))).Litres);
    }
    [Theory]
    [InlineData(0)] [InlineData(-1)] [InlineData(10001)]
    public void RejectsInvalidThreshold(int threshold)=>Assert.Equal(400,Assert.Throws<ManagementException>(()=>FuelEvents.Detect([],threshold)).Status);
}
