using System.Text.Json;
using TrackNet.Collectors.VitexLegacy;
using TrackNet.Gps;
using Xunit;

namespace TrackNet.Api.Tests;

public sealed class GpsQualityTests
{
    internal const string ProductionFrame = "D700299C12181B0E5D043BE81C030A04052341407C40429A19EBD200500C42E07703000000FB280C8C728436";
    internal static readonly DateTimeOffset Now = new(2026, 12, 10, 7, 28, 53, TimeSpan.Zero);
    internal static GpsQualityOptions RectangleOnly() => new()
    {
        UkraineOnly = false, HabitatArea = new() { Enabled = true, TopLeft = "52.5,22.0", BottomRight = "44.2,40.4" }
    };
    private static GpsRecord Position => new(Now.AddMinutes(-1), 50.45m, 30.52m, 90, 12, 40, 120,
        new("fixture", 0, 0, 0, [new(1, "01")]), new(8192, 3, 1, 0, 11, 22, 33));

    [Theory]
    [InlineData(50.45, 30.52, true)]
    [InlineData(44.95, 34.1, true)]
    [InlineData(48, 37.8, true)]
    [InlineData(47, 28.83, false)]
    [InlineData(51.24, 22.57, false)]
    [InlineData(0, 0, false)]
    public void AllCollectorDefaultsUseUkraineBorder(double lat, double lon, bool valid)
    {
        var options = GpsQualityOptions.Read(new Microsoft.Extensions.Configuration.ConfigurationManager());
        var point = Position with { Latitude = (decimal)lat, Longitude = (decimal)lon };
        Assert.Equal(valid, new GpsQualityPolicy(options).Evaluate(point, Now).Quality == null);
    }

    [Fact]
    public void UkraineBoundaryIncludesExactVertex()
    {
        var policy = new GpsQualityPolicy(new() { UkraineOnly = true });
        Assert.Null(policy.Evaluate(Position with { Latitude = 52.3736133m, Longitude = 33.1961838m }, Now).Quality);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(-7)]
    public void FuturePolicyUsesStrictThresholdAndRetainsValidNavigation(int offset)
    {
        var received = Now.ToOffset(TimeSpan.FromHours(offset));
        var discard = new GpsQualityPolicy();
        var correct = new GpsQualityPolicy(new() { FuturePolicy = FutureGpsPolicy.ServerTime });
        var boundary = Position with { Time = Now.AddSeconds(60) };
        Assert.False(discard.ShouldDiscard(boundary, received));
        Assert.Same(boundary, correct.Evaluate(boundary, received));
        var archived = Position;
        Assert.Same(archived, correct.Evaluate(archived, Now));
        var future = Position with { Time = boundary.Time.AddTicks(1) };
        Assert.True(discard.ShouldDiscard(future, received));
        Assert.False(correct.ShouldDiscard(future, received));
        var saved = correct.Evaluate(future, received);
        Assert.Equal(Now, saved.Time);
        Assert.True(saved.Quality!.CoordinatesValid);
        Assert.Equal(future.Time, saved.Quality.DeviceTime);
        Assert.Equal(future, saved with { Time = future.Time, Quality = null });
    }

    [Fact]
    public void ConfiguredToleranceAppliesToBothPolicies()
    {
        var config = new Microsoft.Extensions.Configuration.ConfigurationManager();
        config["Gps:Quality:MaxFutureSeconds"] = "0";
        var future = Position with { Time = Now.AddSeconds(1) };
        Assert.True(new GpsQualityPolicy(GpsQualityOptions.Read(config)).ShouldDiscard(future, Now));
        config["Gps:Quality:FuturePolicy"] = "ServerTime";
        Assert.Equal(Now, new GpsQualityPolicy(GpsQualityOptions.Read(config)).Evaluate(future, Now).Time);
        config["Gps:Quality:MaxFutureSeconds"] = "300";
        Assert.Same(future, new GpsQualityPolicy(GpsQualityOptions.Read(config)).Evaluate(future, Now));
    }

    [Fact]
    public void ProductionPacketKeepsPeripheralInputsAndOriginalGpsButUsesServerTime()
    {
        var raw = LegacyPacket.Decode(Convert.FromHexString(ProductionFrame).AsSpan(3)).Position();
        var saved = new GpsQualityPolicy(RectangleOnly()).Evaluate(raw, Now);
        Assert.Equal(Now, saved.Time);
        Assert.Equal(raw.LegacyInputs, saved.LegacyInputs);
        Assert.Equal(raw.Telemetry, saved.Telemetry);
        Assert.Null(saved.Speed); Assert.Equal(0, saved.Satellites); Assert.Equal(0, saved.DistanceMeters);
        Assert.NotNull(saved.Quality); Assert.False(saved.Quality.CoordinatesValid);
        Assert.Equal(new[] { "device-time", "outside-habitat" }, saved.Quality.Reasons);
        Assert.Equal(2028, saved.Quality.DeviceTime.Year);
        Assert.Equal(raw.Latitude, saved.Quality.Latitude); Assert.Equal(raw.Longitude, saved.Quality.Longitude);
        Assert.Equal(210, saved.Quality.Speed);
        PostgresGpsStore.Validate(saved);
    }

    [Theory]
    [InlineData(52.5, 22.0, true)]
    [InlineData(44.2, 40.4, true)]
    [InlineData(50.45, 30.52, true)]
    [InlineData(52.50001, 30, false)]
    [InlineData(44.19999, 30, false)]
    [InlineData(50, 21.99999, false)]
    [InlineData(50, 40.40001, false)]
    public void RectangleIncludesEdgesAndRejectsOutside(double lat, double lon, bool valid)
    {
        var raw = Position with { Latitude = (decimal)lat, Longitude = (decimal)lon };
        var saved = new GpsQualityPolicy(RectangleOnly()).Evaluate(raw, Now);
        Assert.Equal(valid, saved.Quality == null);
        if (valid) Assert.Same(raw, saved);
        else Assert.Equal(Now, saved.Time);
    }

    [Theory]
    [InlineData("50,30", "51,31")]
    [InlineData("51,31", "50,30")]
    [InlineData("51,30", "51,31")]
    [InlineData("91,30", "50,31")]
    [InlineData("51,30,0", "50,31")]
    [InlineData(null, null)]
    public void EnabledRectangleRejectsMissingReversedAndMalformedCorners(string? top, string? bottom)
    {
        var options = new GpsQualityOptions { HabitatArea = new() { Enabled = true, TopLeft = top, BottomRight = bottom } };
        Assert.Throws<InvalidOperationException>(() => new GpsQualityPolicy(options));
    }

    [Fact]
    public void DisabledAreaDoesNotInventARegionAndSpeedLimitIsOptional()
    {
        var india = Position with { Latitude = 12.03m, Longitude = 77.05m, Speed = 210 };
        Assert.Same(india, new GpsQualityPolicy(new() { UkraineOnly = false }).Evaluate(india, Now));
        var options = new GpsQualityOptions { UkraineOnly = false, MaxSpeedKmh = 160 };
        Assert.Contains("speed", new GpsQualityPolicy(options).Evaluate(india, Now).Quality!.Reasons);
        Assert.Null(new GpsQualityPolicy(options).Evaluate(Position, Now).Quality);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(360, 360)]
    [InlineData(361, 1)]
    [InlineData(720, 360)]
    [InlineData(721, 1)]
    [InlineData(65535, 15)]
    public void DirectionWrapsWithoutLosingNavigation(int direction, int expected)
    {
        var raw = Position with { Direction = direction };
        var saved = new GpsQualityPolicy().Evaluate(raw, Now);
        Assert.Equal(raw with { Direction = expected }, saved);
        PostgresGpsStore.Validate(saved);
    }

    [Fact]
    public void ServerTimeCorrectionPreservesOriginalDirectionInDiagnostics()
    {
        var raw = Position with { Direction = 370, Time = Now.AddMinutes(2) };
        var saved = new GpsQualityPolicy(new() { FuturePolicy = FutureGpsPolicy.ServerTime }).Evaluate(raw, Now);
        Assert.Equal(10, saved.Direction);
        Assert.True(saved.Quality!.CoordinatesValid);
        Assert.Equal(370, saved.Quality.Direction);
        PostgresGpsStore.Validate(saved);
    }

    [Fact]
    public void InvalidCalendarAndDirectionAreDataQualityNotTransportErrors()
    {
        var body = Convert.FromHexString(ProductionFrame)[5..^2];
        body[4 + 4] = 99; // Month in the GPS payload, after UID.
        var raw = LegacyPacket.Decode(LegacyPacket.Frame(156, 0x12, body).AsSpan(3)).Position();
        Assert.Equal(DateTimeOffset.MinValue, raw.Time);
        var saved = new GpsQualityPolicy().Evaluate(raw with { Direction = -1 }, Now);
        Assert.Contains("device-time", saved.Quality!.Reasons);
        Assert.Contains("direction", saved.Quality.Reasons);
        Assert.NotNull(saved.Telemetry);
    }

    [Theory]
    [InlineData(50.45, 30.52)] // Kyiv
    [InlineData(50.33, 30.68)] // Bortnychi
    [InlineData(50.51111, 30.79)] // Brovary
    [InlineData(50.35051, 30.95263)] // Boryspil
    public void KvkRectangleCoversRequestedPlaces(double latitude, double longitude)
    {
        var policy = new GpsQualityPolicy(new() { HabitatArea = new() { Enabled = true, TopLeft = "50.65,30.20", BottomRight = "50.20,31.10" } });
        Assert.Null(policy.Evaluate(Position with { Latitude = (decimal)latitude, Longitude = (decimal)longitude }, Now).Quality);
    }

    [Fact]
    public void ValidGpsJsonDoesNotChangeWithOptionalQualityField()
    {
        Assert.DoesNotContain("Quality", JsonSerializer.Serialize(Position));
    }
}
