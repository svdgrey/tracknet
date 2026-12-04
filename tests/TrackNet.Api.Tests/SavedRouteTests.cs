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
    public void GpsTracksPreserveLargeTracksAndValidateCoordinatesAndTime()
    {
        var points=Enumerable.Range(0,601).Select(i=>new {time=new DateTime(2020,3,28,8,0,0).AddSeconds(i),latitude=50.4,longitude=30.5,speed=0}).ToArray();
        string Data(object tracks)=>JsonSerializer.Serialize(new {kind="gps-track",tracks,source=new{vehicleId=7,vehicleName="Vehicle",from="2020-03-28",to="2020-03-28",fromTime="00:00",toTime="23:59"}});
        var data=Data(new[]{points});RouteWaypoints.Validate(data);
        Assert.Equal(601,JsonDocument.Parse(data).RootElement.GetProperty("tracks")[0].GetArrayLength());
        foreach(var invalid in new[]{Data(Array.Empty<object>()),Data(new[]{points.Reverse().ToArray()}),data.Replace("50.4","100.4"),data.Replace("2020-03-28","invalid")})
            Assert.Equal(400,Assert.Throws<ManagementException>(()=>RouteWaypoints.Validate(invalid)).Status);
    }
    [Fact]
    public void WaypointsAcceptLegacyDraftsAndMetadataButRejectMalformedCoordinates()
    {
        foreach (var data in new[] { "", "[]", "[{\"latLng\":null,\"name\":\"\",\"options\":{}}]", "[{\"latLng\":{\"lat\":-90,\"lng\":180},\"name\":\"Point\",\"options\":{\"allowUTurn\":true}}]" }) RouteWaypoints.Validate(data);
        foreach (var data in new[] { "{}", "null", "broken", "[null]", "[{}]", "[{\"latLng\":{\"lat\":91,\"lng\":30}}]", "[{\"latLng\":{\"lat\":50,\"lng\":181}}]", "[{\"latLng\":{\"lat\":\"50\",\"lng\":30}}]", "[{\"latLng\":null,\"name\":4}]", new string(' ', 250001), "[" + string.Join(',', Enumerable.Repeat("{\"latLng\":null}", 501)) + "]" })
            Assert.Equal(400, Assert.Throws<ManagementException>(() => RouteWaypoints.Validate(data)).Status);
    }
    [ManagementDatabaseFact]
    public async Task GpsTrackRoutesKeepVehicleVisibilityOnListReadWriteAndDelete()
    {
        await using var db=new TrackNetDbContext(new DbContextOptionsBuilder<TrackNetDbContext>().UseNpgsql(Environment.GetEnvironmentVariable("TRACKNET_TEST_CONNECTION")).Options);
        var actor=await db.Principals.Where(p=>p.Enabled&&p.Group!=null&&p.Group.System).Select(p=>p.Id).FirstAsync();
        var vehicle=await new TrackNet.Api.Vehicles.VehicleReader(db).VisibleVehicles(actor).Select(v=>v.Id).FirstAsync();
        var service=new SavedRouteManagement(db,new EphemeralDataProtectionProvider());
        var json=new JsonSerializerOptions(JsonSerializerDefaults.Web);
        async Task<SavedRouteUpdate> Read(int who,int id){var row=JsonSerializer.SerializeToElement(await service.Read(who,id,default),json);return new(row.GetProperty("name").GetString()!,row.GetProperty("data").GetString()!,row.GetProperty("version").GetString()!);}
        var data=JsonSerializer.Serialize(new{kind="gps-track",tracks=new[]{new[]{new{time="2020-03-28T08:00:00",latitude=50,longitude=30,speed=0}}},source=new{vehicleId=vehicle,vehicleName="test",from="2020-03-28",to="2020-03-28",fromTime="00:00",toTime="23:59"}});
        var denied=-1;var id=0;
        try{
            var draft=await Read(actor,0);id=await service.Save(actor,0,draft with{Name="gps-route-test",Data=data},default);
            var stored=await Read(actor,id);Assert.Equal(data,stored.Data);
            Assert.Equal(400,(await Assert.ThrowsAsync<ManagementException>(()=>service.Save(actor,id,stored with{Data=data.Replace("\"latitude\":50","\"latitude\":51")},default))).Status);

            var processed=System.Text.Json.Nodes.JsonNode.Parse(stored.Data)!;
            processed["processed"]=JsonSerializer.SerializeToNode(new{segments=new[]{new{coordinates=new[]{new[]{30.0,50.0},new[]{30.001,50.001}},confidence=0.8}},inputPointCount=1,matchedPointCount=1,unmatchedPointCount=0,geometryPointCount=3,simplifiedPointCount=2,toleranceMeters=5});
            await service.Save(actor,id,stored with{Data=processed.ToJsonString()},default);stored=await Read(actor,id);
            Assert.True(JsonElement.DeepEquals(JsonDocument.Parse(data).RootElement.GetProperty("tracks"),JsonDocument.Parse(stored.Data).RootElement.GetProperty("tracks")));
            Assert.Equal(2,JsonDocument.Parse(stored.Data).RootElement.GetProperty("processed").GetProperty("simplifiedPointCount").GetInt32());
            var list=JsonSerializer.SerializeToElement(await service.List(denied,default),json);
            Assert.DoesNotContain(list.EnumerateArray(),r=>r.GetProperty("id").GetInt32()==id);
            Assert.Equal(404,(await Assert.ThrowsAsync<ManagementException>(()=>service.Read(denied,id,default))).Status);
            Assert.Equal(404,(await Assert.ThrowsAsync<ManagementException>(()=>service.Save(denied,id,stored,default))).Status);
            Assert.Equal(404,(await Assert.ThrowsAsync<ManagementException>(()=>service.Delete(denied,id,stored.Version,default))).Status);
            Assert.Equal(400,(await Assert.ThrowsAsync<ManagementException>(()=>service.Save(actor,id,stored with{Data="[]"},default))).Status);
            var deniedDraft=await Read(denied,0);
            Assert.Equal(404,(await Assert.ThrowsAsync<ManagementException>(()=>service.Save(denied,0,deniedDraft with{Data=data},default))).Status);
        }finally{if(id!=0)await db.Routes.Where(r=>r.Id==id).ExecuteDeleteAsync();}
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
