using TrackNet.Gps;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace TrackNet.Api.Tests;

public sealed class GpsAntiSpoofTests
{
    [Fact]
    public void CollectorSettingsBindAndRejectUnsafeLimits()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        Assert.True(GpsQualityOptions.Read(config).AntiSpoofEnabled);
        config["Gps:Quality:AntiSpoofEnabled"] = "false";
        config["Gps:Quality:AntiSpoof:MaxSpeedKmh"] = "190";
        var options = GpsQualityOptions.Read(config);
        Assert.False(options.AntiSpoofEnabled);
        Assert.Equal(new AntiSpoofLimits(MaxSpeedKmh: 190), options.AntiSpoof);
        config["Gps:Quality:AntiSpoof:RecoveryPoints"] = "0";
        Assert.Throws<ArgumentOutOfRangeException>(() => GpsQualityOptions.Read(config));
    }

    private static TrackFix At(int seconds, int meters, int speed = 0) =>
        new(new DateTime(2026, 12, 19).AddSeconds(seconds), 50m + meters / 111195m, 30m, speed);

    [Fact]
    public void Fast_steps_stay_blocked_even_when_anchor_becomes_reachable()
    {
        var filter = new GpsAntiSpoof();
        Assert.Equal(FixDecision.Accept, filter.Evaluate(At(0, 0)));
        Assert.Equal(FixDecision.Jump, filter.Evaluate(At(1, 15000)));
        for (int i = 2; i <= 900; i++)
            Assert.Equal(FixDecision.Impossible, filter.Evaluate(At(i, 15000 + i % 2 * 250, 177)));
        Assert.True(filter.Active);
    }

    [Fact]
    public void Return_needs_five_fixes_and_restarts_segment()
    {
        var filter = new GpsAntiSpoof();
        filter.Evaluate(At(0, 0));
        filter.Evaluate(At(1, 15000));
        for (int i = 2; i <= 5; i++)
            Assert.Equal(FixDecision.Recovering, filter.Evaluate(At(i, 5)));
        Assert.Equal(FixDecision.Unordered, filter.Evaluate(At(5, 10)));
        Assert.Equal(FixDecision.Resume, filter.Evaluate(At(6, 6)));
        Assert.False(filter.Active);
        Assert.Equal(FixDecision.Accept, filter.Evaluate(At(7, 9)));
    }

    [Fact]
    public void Stable_false_location_is_blocked_until_reachable_and_speed_consistent()
    {
        var filter = new GpsAntiSpoof();
        filter.Evaluate(At(0, 0));
        filter.Evaluate(At(1, 15000));
        for (int i = 2; i <= 10; i++)
            Assert.Equal(FixDecision.Impossible, filter.Evaluate(At(i, 15000)));
        for (int i = 300; i < 308; i++)
            Assert.Equal(FixDecision.Recovering, filter.Evaluate(At(i, 15000, 177)));
        for (int i = 308; i < 312; i++)
            Assert.Equal(FixDecision.Recovering, filter.Evaluate(At(i, 15000)));
        Assert.Equal(FixDecision.Resume, filter.Evaluate(At(312, 15000)));
    }

    [Fact]
    public void Small_noise_and_realistic_trip_do_not_trigger()
    {
        var filter = new GpsAntiSpoof();
        filter.Evaluate(At(0, 0));
        Assert.Equal(FixDecision.Accept, filter.Evaluate(At(1, 75)));
        Assert.Equal(FixDecision.Accept, filter.Evaluate(At(1800, 15000)));
        Assert.Equal(FixDecision.Unordered, filter.Evaluate(At(500, 100)));
        Assert.Equal(FixDecision.Accept, filter.Evaluate(At(1801, 15003)));
    }
}
