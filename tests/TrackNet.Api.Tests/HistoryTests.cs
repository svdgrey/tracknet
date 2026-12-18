using Microsoft.EntityFrameworkCore;
using Npgsql;
using TrackNet.Api.Monitoring;
using TrackNet.Api.Users;
using TrackNet.Api.Vehicles;
using TrackNet.Data;
using TrackNet.Data.Entities;
using Xunit;

namespace TrackNet.Api.Tests;

[Collection("Database")]
public sealed class HistoryTests
{
    private static readonly DateTime Start = new(2001, 12, 15, 0, 0, 0, DateTimeKind.Unspecified);
    private static PositionPoint Point(int seconds, int? speed, int distance = 100) => new(Start.AddSeconds(seconds), 1, 0, 50, 30, speed, 0, 8, distance);
    [Theory]
    [InlineData("2024-01-01", "2024-02-01")]
    [InlineData("2024-02-30", "2024-02-30")]
    [InlineData("2024-02-02", "2024-02-01")]
    [InlineData("2024-02-01T00:00:00Z", "2024-02-02")]
    [InlineData("9999-12-31", "9999-12-31")]
    public void InvalidRangesAreRejected(string from, string to) => Assert.Equal(400, Assert.Throws<ManagementException>(() => HistoryReader.Range(from, to)).Status);
    [Fact]
    public void TimeBoundsIncludeFinalMinuteWithoutTimezoneConversion()
    {
        var range = HistoryReader.TimedRange("2024-03-31", "2024-03-31", "08:15", "10:30");
        Assert.Equal(new DateTime(2024,3,31,8,15,0), range.From);
        Assert.Equal(new DateTime(2024,3,31,10,31,0), range.Until);
        Assert.Equal(DateTimeKind.Unspecified, range.From.Kind);
        Assert.Equal(HistoryReader.Range("2024-03-31","2024-03-31"), HistoryReader.TimedRange("2024-03-31","2024-03-31",null,null));
        Assert.Equal(new DateTime(2024,4,2),HistoryReader.TimedRange("2024-03-31","2024-04-01","23:00","23:59").Until);
        Assert.Equal(TimeSpan.FromMinutes(1),HistoryReader.TimedRange("2024-03-31","2024-03-31","10:30","10:30").Until-range.Until.AddMinutes(-1));
    }
    [Theory]
    [InlineData("25:00","23:59")]
    [InlineData("12:00","11:59")]
    [InlineData("08:60","23:59")]
    [InlineData("08:00:00","23:59")]
    [InlineData("","23:59")]
    public void InvalidTimesAreRejected(string start,string end) => Assert.Equal(400,Assert.Throws<ManagementException>(()=>HistoryReader.TimedRange("2024-01-01","2024-01-01",start,end)).Status);
    [Fact]
    public void DatesAreInclusiveWithExclusiveMidnightAndNoTimezoneConversion()
    {
        var range = HistoryReader.Range("2024-02-01", "2024-03-02");
        Assert.Equal(31, (range.Until - range.From).TotalDays);
        Assert.Equal(DateTimeKind.Unspecified, range.From.Kind);
        Assert.Equal(new DateTime(2024, 3, 3), range.Until);
        Assert.Equal(1, (HistoryReader.Range("2024-03-31", "2024-03-31").Until - new DateTime(2024, 3, 31)).TotalDays);
    }
    [Theory]
    [InlineData(null, 3600)]
    [InlineData("180", 10800)]
    [InlineData("15", 900)]
    public void TrackGapIncludesTheExactLimitForHistoryAndCollectors(string? minutes, int seconds)
    {
        var config = new Microsoft.Extensions.Configuration.ConfigurationManager();
        if (minutes != null) config["Gps:TrackGapMinutes"] = minutes;
        var gap = GpsTrackGap.Read(config);
        var collector = TrackNet.Gps.GpsQualityOptions.Read(config).TrackGap;
        Assert.True(collector.Connects(Start, Start.AddSeconds(seconds)));
        Assert.False(collector.Connects(Start, Start.AddSeconds(seconds + 1)));
        var history = HistoryReader.Analyze([Point(0, 20), Point(seconds, 20), Point(2 * seconds + 1, 20)], gap);
        Assert.Equal(1, history.GapCount);
        Assert.Equal(2, history.Tracks.Length);
        Assert.Equal(2, history.Tracks[0].Length);
        Assert.Equal(100, history.DistanceMeters);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public void WorkdayParkingSeparatesTripsButOnlyMissingFixesSplitTheLine(bool reportsWhileParked, int tracks)
    {
        var points = new List<PositionPoint> { Point(0, 35), Point(600, 0) };
        if (reportsWhileParked)
            for (var hour = 1; hour <= 8; hour++) points.Add(Point(hour * 3600, 0, 0));
        points.Add(Point(9 * 3600, 30));
        points.Add(Point(9 * 3600 + 600, 0));
        var result = HistoryReader.Analyze(points, new GpsTrackGap(180));
        Assert.Equal(tracks, result.Tracks.Length);
        Assert.Equal(2, result.Trips.Length);
        Assert.Equal(reportsWhileParked ? 31800L : (long?)null, result.Trips[1].StopBeforeSeconds);
        Assert.Equal(reportsWhileParked ? (long?)null : 31800L, result.Trips[1].EstimatedStopBeforeSeconds);
        Assert.Equal(200, result.DistanceMeters);
    }

    [Theory]
    [InlineData(0, 0.00089, true)]
    [InlineData(0, 0.00091, false)]
    [InlineData(35, 0, false)]
    public void SilentParkingRequiresNearbyFixAndEvidenceOfStopping(int speed, double offset, bool estimated)
    {
        var result = HistoryReader.Analyze([Point(0, speed), Point(12000, 30) with { Latitude = 50m + (decimal)offset },
            Point(12100, 0)]);
        Assert.Equal(estimated ? 12000L : (long?)null, Assert.Single(result.Trips).EstimatedStopBeforeSeconds);
        Assert.Equal(100, result.DistanceMeters);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    public void InvalidGapIsRejectedAtStartup(string value)
    {
        var config = new Microsoft.Extensions.Configuration.ConfigurationManager { ["Gps:TrackGapMinutes"] = value };
        Assert.Throws<ArgumentOutOfRangeException>(() => GpsTrackGap.Read(config));
    }

    [Fact]
    public void IsolatedFixesRemainVisibleButCannotFormATrip()
    {
        var result = HistoryReader.Analyze([
            Point(0, 20), Point(10, null), Point(20, 24), Point(20, 25), Point(3621, 20)
        ]);
        Assert.Equal(1, result.InvalidPointCount);
        Assert.Equal(2, result.GapCount);
        Assert.Equal(4, result.Tracks.Length);
        Assert.All(result.Tracks, track => Assert.Single(track));
        Assert.Empty(result.Trips);
        Assert.Equal(0, result.DistanceMeters);
    }

    [Fact]
    public void LegacyThresholdsMergeShortStopsWithoutDoubleCountingDistance()
    {
        var result = HistoryReader.Analyze([Point(0, 20, 9999), Point(60, 20), Point(120, 0), Point(180, 20), Point(240, 20), Point(300, 0), Point(660, 20), Point(720, 0)]);
        Assert.Equal(2, result.Trips.Length);
        Assert.Equal(500, result.Trips[0].DistanceMeters);
        Assert.Equal(300, result.Trips[0].DurationSeconds);
        Assert.Null(result.Trips[0].StopBeforeSeconds);
        Assert.Equal(360, result.Trips[1].StopBeforeSeconds);
        Assert.Equal(600, result.DistanceMeters);
        Assert.True(result.Trips[1].EndedWithStop);
        Assert.Empty(HistoryReader.Analyze([Point(0, 20), Point(30, 0)]).Trips);
        Assert.Empty(HistoryReader.Analyze([Point(0, 4), Point(300, 4)]).Trips);
    }
    [Fact]
    public void GapsInvalidCoordinatesAndUnknownSpeedDoNotBecomeTravelOrStops()
    {
        var result = HistoryReader.Analyze([Point(0, 20), Point(60, 20), Point(70, 0) with { Latitude = 91 },
            Point(80, 20), Point(140, 20), Point(150, null), Point(160, 20), Point(220, 20), Point(4000, 20), Point(4060, 20, -10)]);
        Assert.Equal(2, result.InvalidPointCount); Assert.Equal(1, result.GapCount);
        Assert.Equal(4, result.Tracks.Length); Assert.Equal(4, result.Trips.Length);
        Assert.All(result.Trips, t => { Assert.Null(t.StopBeforeSeconds); Assert.False(t.EndedWithStop); });
        Assert.Equal(300, result.DistanceMeters);
    }
    [ManagementDatabaseFact]
    public async Task HistoryUsesVisibilityExclusiveEndAndRefusesPartialResults()
    {
        await using var source = NpgsqlDataSource.Create(Environment.GetEnvironmentVariable("TRACKNET_TEST_CONNECTION")!);
        await using var db = new TrackNetDbContext(new DbContextOptionsBuilder<TrackNetDbContext>().UseNpgsql(source).Options);
        var name = "history-" + Guid.NewGuid().ToString("N");
        var vehicle = new Vehicle { Name = name, ImageId = 1 };
        var profile = new UserGroup { Name = name, Rights = "{}", System = false };
        db.AddRange(vehicle, profile); await db.SaveChangesAsync();
        Principal? actor = null;
        try
        {
            actor = new Principal { Username = name, Password = "!oidc:test", Enabled = true, Firstname = "", Lastname = "", Email = "", GroupId = profile.Id,
                AuthorityId = await db.UserAuthorities.Where(a => a.Name == "ROLE_USER").Select(a => a.Id).FirstAsync() };
            db.Add(actor); await db.SaveChangesAsync();
            var history = new HistoryReader(new VehicleReader(db), new PositionReader(source));
            Assert.Equal(404, (await Assert.ThrowsAsync<ManagementException>(() => history.Read(actor.Id, vehicle.Id, "2001-12-15", "2001-12-15", default))).Status);
            await db.Database.ExecuteSqlAsync($"INSERT INTO public.vehicle_visibility(user_id,vehicle_id) VALUES ({actor.Id},{vehicle.Id})");
            foreach (var seconds in new[] { 0, 60, 120, 86400 }) {
                await db.Database.ExecuteSqlAsync($"INSERT INTO public.position(time,mobile_id,state,latitude,longitude,speed,distance,digital_im,digital_is,digital_os,analog_is1,analog_is2,analog_is3) VALUES ('2001-12-15'::timestamp + {seconds} * interval '1 second',{vehicle.Id},0,50,30,20,100,0,0,0,0,0,0)");
            }
            Assert.Equal(3, (await history.Read(actor.Id, vehicle.Id, "2001-12-15", "2001-12-15", default)).PointCount);
            Assert.Equal(4, (await history.Read(actor.Id, vehicle.Id, "2001-12-15", "2001-12-16", default)).PointCount);
            Assert.Equal(0, (await history.Read(actor.Id, vehicle.Id, "2001-12-14", "2001-12-14", default)).PointCount);
            var lastReader = new PositionReader(source);
            Assert.Null((await lastReader.ReadLastAsync(vehicle.Id, Start.AddSeconds(-1))).Point);
            var last = await lastReader.ReadLastAsync(vehicle.Id, Start.AddSeconds(60));
            Assert.Equal(Start.AddSeconds(60), last.Point!.Time); Assert.False(last.Ambiguous);
            Assert.Equal(0, last.Point.Battery); Assert.Equal(0, last.Point.Onboard);
            Assert.Equal(Start.AddSeconds(120), (await lastReader.ReadLastAsync(vehicle.Id, Start.AddSeconds(86399))).Point!.Time);
            await db.Database.ExecuteSqlAsync($"INSERT INTO public.position_y2001m12(time,mobile_id,state,latitude,longitude,speed,distance,digital_im,digital_is,digital_os,analog_is1,analog_is2,analog_is3) SELECT '2001-12-17'::timestamp + n * interval '0.1 second',{vehicle.Id},0,50,30,20,1,0,0,0,0,0,0 FROM generate_series(0,100000) n");
            Assert.Equal(422, (await Assert.ThrowsAsync<ManagementException>(() => history.Read(actor.Id, vehicle.Id, "2001-12-17", "2001-12-17", default))).Status);
            await db.Database.ExecuteSqlAsync($"DELETE FROM public.vehicle_visibility WHERE user_id={actor.Id}");
            Assert.Equal(404, (await Assert.ThrowsAsync<ManagementException>(() => history.Read(actor.Id, vehicle.Id, "2001-12-15", "2001-12-15", default))).Status);
        }
        finally
        {
            await db.Database.ExecuteSqlAsync($"DELETE FROM public.position_y2001m12 WHERE mobile_id={vehicle.Id}");
            await db.Vehicles.Where(v => v.Id == vehicle.Id).ExecuteDeleteAsync();
            if (actor != null) await db.Principals.Where(p => p.Id == actor.Id).ExecuteDeleteAsync();
            await db.UserGroups.Where(g => g.Id == profile.Id).ExecuteDeleteAsync();
        }
    }
}
