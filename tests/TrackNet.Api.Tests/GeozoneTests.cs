using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using TrackNet.Api.Geozones;
using TrackNet.Api.Users;
using TrackNet.Data;
using Xunit;

namespace TrackNet.Api.Tests;

[Collection("Database")]
public sealed class GeozoneTests
{
    [ManagementDatabaseFact]
    public async Task MonitoringIncludesSharedZonesAndIsolatesDamagedLegacyGeometry()
    {
        await using var db = new TrackNetDbContext(new DbContextOptionsBuilder<TrackNetDbContext>().UseNpgsql(Environment.GetEnvironmentVariable("TRACKNET_TEST_CONNECTION")).Options);
        await using var tx = await db.Database.BeginTransactionAsync();
        var good = new TrackNet.Data.Entities.Geozone { Name = "monitoring-valid", Shapes = Shape("[" + Ring + "]") };
        var broken = new TrackNet.Data.Entities.Geozone { Name = "monitoring-invalid", Shapes = "broken JSON" };
        db.Geozones.AddRange(good, broken); await db.SaveChangesAsync();
        var reader = new TrackNet.Api.Monitoring.MonitoringReader(db, new TrackNet.Api.Vehicles.VehicleReader(db));
        var actor = await db.Principals.Select(p => p.Id).FirstAsync();
        var result = JsonSerializer.SerializeToElement(await reader.Read(actor, default), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var zones = result.GetProperty("geozones").EnumerateArray().ToArray();
        Assert.Equal(good.Shapes, zones.Single(g => g.GetProperty("id").GetInt32() == good.Id).GetProperty("shapes").GetString());
        Assert.Equal(JsonValueKind.Null, zones.Single(g => g.GetProperty("id").GetInt32() == broken.Id).GetProperty("shapes").ValueKind);
        Assert.Equal("broken JSON", (await db.Geozones.AsNoTracking().SingleAsync(g => g.Id == broken.Id)).Shapes);
        await tx.RollbackAsync();
    }
    private static string Shape(string coordinates, string type = "Polygon") => "{\"type\":\"FeatureCollection\",\"features\":[{\"type\":\"Feature\",\"properties\":{\"label\":\"old\"},\"geometry\":{\"type\":\"" + type + "\",\"coordinates\":" + coordinates + "}}]}";
    private const string Ring = "[[30,50],[31,50],[31,51],[30,51],[30,50]]";
    [Fact]
    public void ZoomVisibilityValidatesOnWriteWithoutChangingReportGeometry()
    {
        string WithVisibility(string value) => Shape("[" + Ring + "]").Insert(1, "\"visibility\":" + value + ",");
        foreach (var value in new[] { "{}", "{\"minZoom\":null,\"maxZoom\":null}", "{\"minZoom\":0,\"maxZoom\":19}", "{\"minZoom\":12,\"maxZoom\":12}" })
        {
            GeozoneGeometry.Validate(WithVisibility(value));
            Assert.Equal(GeozoneGeometry.Parse(Shape("[" + Ring + "]"))[0].Area, GeozoneGeometry.Parse(WithVisibility(value))[0].Area);
        }
        foreach (var value in new[] { "null", "{\"minZoom\":-1}", "{\"maxZoom\":20}", "{\"minZoom\":2.5}", "{\"minZoom\":\"12\"}", "{\"minZoom\":15,\"maxZoom\":10}" })
            Assert.Equal(400, Assert.Throws<ManagementException>(()=>GeozoneGeometry.Validate(WithVisibility(value))).Status);
    }
    [Fact]
    public void GeometryAcceptsLegacyPolygonsHolesAndMultipolygons()
    {
        GeozoneGeometry.Validate(GeozoneGeometry.Empty);
        GeozoneGeometry.Validate(Shape("[" + Ring + "]"));
        GeozoneGeometry.Validate(Shape("[" + Ring + ",[[30.2,50.2],[30.2,50.4],[30.4,50.4],[30.4,50.2],[30.2,50.2]]]"));
        GeozoneGeometry.Validate(Shape("[[" + Ring + "]]", "MultiPolygon"));
    }
    [Fact]
    public void GeometryRejectsBrokenRingsSelfIntersectionsAndInvalidHoles()
    {
        foreach (var value in new[] { "{}", "not JSON", Shape("[" + Ring + "]", "LineString"),
            Shape("[[[30,50],[31,50],[31,51],[30,51]]]"),
            Shape("[[[30,50],[31,51],[30,51],[31,50],[30,50]]]"),
            Shape("[[[30,50],[31,50],[32,50],[30,50]]]"),
            Shape("[[[200,50],[201,50],[201,51],[200,50]]]"),
            Shape("[" + Ring + ",[[32,52],[33,52],[33,53],[32,52]]]"),
            Shape("[[[30,50,1],[31,50,1],[31,51,1],[30,50,1]]]"),
            new string(' ', 500001) })
            Assert.Equal(400, Assert.Throws<ManagementException>(() => GeozoneGeometry.Validate(value)).Status);
    }
    [ManagementDatabaseFact]
    public async Task GeozoneWritesPreserveLegacyGeometryAndRejectConflictsAtomically()
    {
        await using var db = new TrackNetDbContext(new DbContextOptionsBuilder<TrackNetDbContext>().UseNpgsql(Environment.GetEnvironmentVariable("TRACKNET_TEST_CONNECTION")).Options);
        foreach (var original in await db.Geozones.AsNoTracking().ToArrayAsync()) GeozoneGeometry.Validate(original.Shapes);
        var service = new GeozoneManagement(db, new EphemeralDataProtectionProvider());
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        async Task<GeozoneUpdate> Read(int actor, int id) {
            var value = JsonSerializer.SerializeToElement(await service.Read(actor, id, default), json);
            return new(value.GetProperty("name").GetString()!, value.GetProperty("shapes").GetString()!, value.GetProperty("version").GetString()!);
        }
        var actor = await db.Principals.Select(p => p.Id).FirstAsync();
        var name = "geozone-test-" + Guid.NewGuid().ToString("N"); var id = 0;
        try
        {
            var draft = await Read(actor, 0);
            var shapes = Shape("[" + Ring + "]");
            id = await service.Save(actor, 0, draft with { Name = name, Shapes = shapes }, default);
            var before = await Read(actor, id);
            Assert.Equal(shapes, before.Shapes);
            Assert.Equal(409, (await Assert.ThrowsAsync<ManagementException>(() => service.Save(actor + 999999, id, before, default))).Status);
            Assert.Equal(400, (await Assert.ThrowsAsync<ManagementException>(() => service.Save(actor, id, before with { Name = "wrong", Shapes = "{}" }, default))).Status);
            Assert.Equal(name, (await Read(actor, id)).Name);
            await service.Save(actor, id, before with { Name = name + "-renamed" }, default);
            Assert.Equal(shapes, (await Read(actor, id)).Shapes);
            Assert.Equal(409, (await Assert.ThrowsAsync<ManagementException>(() => service.Save(actor, id, before, default))).Status);
            Assert.Equal(409, (await Assert.ThrowsAsync<ManagementException>(() => service.Delete(actor, id, before.Version, default))).Status);
            await service.Delete(actor, id, (await Read(actor, id)).Version, default);
            Assert.False(await db.Geozones.AnyAsync(g => g.Id == id));
            Assert.Equal(404, (await Assert.ThrowsAsync<ManagementException>(() => service.Read(actor, id, default))).Status);
        }
        finally { if (id != 0) await db.Geozones.Where(g => g.Id == id).ExecuteDeleteAsync(); }
    }
}
