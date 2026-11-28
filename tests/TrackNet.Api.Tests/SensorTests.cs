using Microsoft.EntityFrameworkCore;
using TrackNet.Api.Monitoring;
using TrackNet.Api.Users;
using TrackNet.Api.Vehicles;
using TrackNet.Data;
using TrackNet.Data.Entities;
using Xunit;

namespace TrackNet.Api.Tests;

[Collection("Database")]
public sealed class SensorTests
{
    [Theory]
    [InlineData(66, "2EE0", "12", "В")]
    [InlineData(67, "0E74", "3.7", "В")]
    [InlineData(68, "01F4", "0.5", "А")]
    [InlineData(16, "0001E240", "123.456", "км")]
    [InlineData(89, "32", "50", "%")]
    [InlineData(202, "F6", "-10", "°C")]
    [InlineData(239, "00", "0", "")]
    public void DecodesUnitsAndSignedValues(int id, string hex, string value, string unit)
    {
        var sensor = TeltonikaSensors.Decode(id, hex);
        Assert.Equal(decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture), sensor.Value); Assert.Equal(unit, sensor.Unit); Assert.Equal("ok", sensor.Status);
    }
    [Theory]
    [InlineData(66, "00", "invalid")]
    [InlineData(66, "ZZZZ", "invalid")]
    [InlineData(239, "02", "invalid")]
    [InlineData(89, "FF", "invalid")]
    [InlineData(201, "00FF", "unknown")]
    [InlineData(500, "AB00FF", "unknown")]
    public void NeverInventsValuesForInvalidOrUnknownSensors(int id, string hex, string status)
    {
        var sensor = TeltonikaSensors.Decode(id, hex);
        Assert.Null(sensor.Value); Assert.Equal(status, sensor.Status); Assert.Equal(hex, sensor.Raw);
    }
    [ManagementDatabaseFact]
    public async Task LatestSnapshotRequiresVisibilityAndDoesNotCarryForwardMissingSensors()
    {
        await using var db = new TrackNetDbContext(new DbContextOptionsBuilder<TrackNetDbContext>().UseNpgsql(Environment.GetEnvironmentVariable("TRACKNET_TEST_CONNECTION")).Options);
        await using var tx = await db.Database.BeginTransactionAsync();
        var name = "sensors-" + Guid.NewGuid().ToString("N");
        var group = new UserGroup { Name = name, Rights = "{}", System = false };
        var vehicle = new Vehicle { Name = name, ImageId = 1 };
        db.AddRange(group, vehicle); await db.SaveChangesAsync();
        var actor = new Principal { Username = name, Password = "!test", Enabled = true, Firstname = "", Lastname = "", Email = "", GroupId = group.Id,
            AuthorityId = await db.UserAuthorities.Where(a => a.Name == "ROLE_USER").Select(a => a.Id).FirstAsync() };
        db.Add(actor); await db.SaveChangesAsync();
        var reader = new SensorReader(db, new VehicleReader(db));
        Assert.Equal(404, (await Assert.ThrowsAsync<ManagementException>(() => reader.Read(actor.Id, vehicle.Id, default))).Status);
        await db.Database.ExecuteSqlAsync($"INSERT INTO public.vehicle_visibility(user_id,vehicle_id) VALUES ({actor.Id},{vehicle.Id})");
        Assert.Null((await reader.Read(actor.Id, vehicle.Id, default)).Time);
        var oldPayload = "{\"Values\":[{\"Id\":239,\"Hex\":\"01\"}]}";
        var newPayload = "{\"Values\":[{\"Id\":66,\"Hex\":\"2EE0\"}]}";
        await db.Database.ExecuteSqlAsync($"INSERT INTO public.tracknet_gps_io(mobile_id,time,source,payload) VALUES ({vehicle.Id},'2001-12-15','teltonika',CAST({oldPayload} AS jsonb)),({vehicle.Id},'2001-12-16','teltonika',CAST({newPayload} AS jsonb))");
        var latest = await reader.Read(actor.Id, vehicle.Id, default);
        Assert.Equal(new DateTime(2001,12,16), latest.Time);
        Assert.Equal(12m, Assert.Single(latest.Sensors).Value);
        await db.Database.ExecuteSqlAsync($"DELETE FROM public.vehicle_visibility WHERE user_id={actor.Id}");
        Assert.Equal(404, (await Assert.ThrowsAsync<ManagementException>(() => reader.Read(actor.Id, vehicle.Id, default))).Status);
        Assert.Equal(404, (await Assert.ThrowsAsync<ManagementException>(() => reader.Read(actor.Id, int.MaxValue, default))).Status);
        await tx.RollbackAsync();
    }
}
