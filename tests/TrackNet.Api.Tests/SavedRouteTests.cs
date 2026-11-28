using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using TrackNet.Api.SavedRoutes;
using TrackNet.Api.Users;
using TrackNet.Data;
using Xunit;

namespace TrackNet.Api.Tests;

[Collection("Database")]
public sealed class SavedRouteTests
{
    [Fact]
    public void WaypointsAcceptLegacyDraftsAndMetadataButRejectMalformedCoordinates()
    {
        foreach (var data in new[] { "", "[]", "[{\"latLng\":null,\"name\":\"\",\"options\":{}}]", "[{\"latLng\":{\"lat\":-90,\"lng\":180},\"name\":\"Point\",\"options\":{\"allowUTurn\":true}}]" }) RouteWaypoints.Validate(data);
        foreach (var data in new[] { "{}", "null", "broken", "[null]", "[{}]", "[{\"latLng\":{\"lat\":91,\"lng\":30}}]", "[{\"latLng\":{\"lat\":50,\"lng\":181}}]", "[{\"latLng\":{\"lat\":\"50\",\"lng\":30}}]", "[{\"latLng\":null,\"name\":4}]", new string(' ', 250001), "[" + string.Join(',', Enumerable.Repeat("{\"latLng\":null}", 501)) + "]" })
            Assert.Equal(400, Assert.Throws<ManagementException>(() => RouteWaypoints.Validate(data)).Status);
    }
    [ManagementDatabaseFact]
    public async Task RouteWritesPreserveLegacyWaypointsAndRejectConflictsAtomically()
    {
        await using var db = new TrackNetDbContext(new DbContextOptionsBuilder<TrackNetDbContext>().UseNpgsql(Environment.GetEnvironmentVariable("TRACKNET_TEST_CONNECTION")).Options);
        foreach (var original in await db.Routes.AsNoTracking().ToArrayAsync()) RouteWaypoints.Validate(original.Data);
        var service = new SavedRouteManagement(db, new EphemeralDataProtectionProvider());
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        async Task<SavedRouteUpdate> Read(int actor, int id) {
            var value = JsonSerializer.SerializeToElement(await service.Read(actor, id, default), json);
            return new(value.GetProperty("name").GetString()!, value.GetProperty("data").GetString()!, value.GetProperty("version").GetString()!);
        }
        var actor = await db.Principals.Select(p => p.Id).FirstAsync();
        var name = "route-test-" + Guid.NewGuid().ToString("N"); var id = 0;
        try
        {
            var draft = await Read(actor, 0);
            var shapes = "[{\"latLng\":{\"lat\":50,\"lng\":30},\"name\":\"Old\",\"options\":{\"allowUTurn\":true}}]";
            id = await service.Save(actor, 0, draft with { Name = name, Data = shapes }, default);
            var before = await Read(actor, id);
            Assert.Equal(shapes, before.Data);
            Assert.Equal(409, (await Assert.ThrowsAsync<ManagementException>(() => service.Save(actor + 999999, id, before, default))).Status);
            Assert.Equal(400, (await Assert.ThrowsAsync<ManagementException>(() => service.Save(actor, id, before with { Name = "wrong", Data = "{}" }, default))).Status);
            Assert.Equal(name, (await Read(actor, id)).Name);
            await service.Save(actor, id, before with { Name = name + "-renamed" }, default);
            Assert.Equal(shapes, (await Read(actor, id)).Data);
            Assert.Equal(409, (await Assert.ThrowsAsync<ManagementException>(() => service.Save(actor, id, before, default))).Status);
            Assert.Equal(409, (await Assert.ThrowsAsync<ManagementException>(() => service.Delete(actor, id, before.Version, default))).Status);
            await service.Delete(actor, id, (await Read(actor, id)).Version, default);
            Assert.False(await db.Routes.AnyAsync(g => g.Id == id));
            Assert.Equal(404, (await Assert.ThrowsAsync<ManagementException>(() => service.Read(actor, id, default))).Status);
        }
        finally { if (id != 0) await db.Routes.Where(g => g.Id == id).ExecuteDeleteAsync(); }
    }
}
