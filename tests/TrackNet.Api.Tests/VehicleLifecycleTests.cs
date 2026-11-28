using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using TrackNet.Api.Users;
using TrackNet.Api.Vehicles;
using TrackNet.Data;
using TrackNet.Data.Entities;
using Xunit;

namespace TrackNet.Api.Tests;

[Collection("Database")]
public sealed class VehicleLifecycleTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static string Version(object value) => JsonSerializer.SerializeToElement(value, Json).GetProperty("version").GetString()!;
    private static async Task<VehicleUpdate> Read(VehicleEditor editor, int actor, int id)
    {
        var value = JsonSerializer.SerializeToElement(await editor.Read(actor, id, default), Json);
        return new(value.GetProperty("data").Deserialize<VehicleFields>(Json)!, Version(value));
    }
    [ManagementDatabaseFact]
    public async Task CreationPhotoReplacementAndDeletionPreserveHistoryAndVisibility()
    {
        await using var db = new TrackNetDbContext(new DbContextOptionsBuilder<TrackNetDbContext>().UseNpgsql(Environment.GetEnvironmentVariable("TRACKNET_TEST_CONNECTION")).Options);
        var prefix = "lifecycle-" + Guid.NewGuid().ToString("N");
        var profile = new UserGroup { Name = prefix, System = false, Rights = "{}" };
        db.Add(profile); await db.SaveChangesAsync();
        Principal? actor = null; int vehicle = 0, group = 0; var photos = new List<int>();
        try
        {
            actor = new Principal { Username = prefix, Password = "!oidc:test", Enabled = true, Firstname = "", Lastname = "", Email = "", GroupId = profile.Id,
                AuthorityId = await db.UserAuthorities.Where(a => a.Name == "ROLE_USER").Select(a => a.Id).FirstAsync() };
            db.Add(actor); await db.SaveChangesAsync();
            var admin = await db.Principals.Where(p => p.Enabled && p.Group != null && p.Group.System).Select(p => p.Id).FirstAsync();
            var reader = new VehicleReader(db);
            var editor = new VehicleEditor(db, reader, new EphemeralDataProtectionProvider());
            group = await editor.SaveGroup(actor.Id, 0, new(prefix, Version(await editor.ReadGroup(actor.Id, 0, default))), default);
            Assert.True(await reader.VisibleGroups(actor.Id).AnyAsync(g => g.Id == group));
            var draft = await Read(editor, actor.Id, 0);
            var module = await db.Modules.Select(m => m.Id).FirstAsync();
            Assert.Equal(403, (await Assert.ThrowsAsync<ManagementException>(() => editor.Save(actor.Id, 0, draft with { Data = draft.Data with { ModuleId = module } }, default))).Status);
            var png = VehiclePhotoTests.Png();
            vehicle = await editor.Save(actor.Id, 0, draft with { Data = draft.Data with { Name = prefix }, Photo = new(VehiclePhotoTests.Url(png)) }, default);
            Assert.True(await reader.VisibleVehicles(actor.Id).AnyAsync(v => v.Id == vehicle));
            var created = await db.Vehicles.AsNoTracking().SingleAsync(v => v.Id == vehicle);
            Assert.Null(created.Latitude); Assert.Null(created.ModuleId);
            photos.Add(created.ImageViewId!.Value);
            Assert.Equal(png, (await editor.ReadPhoto(actor.Id, vehicle, default))!.Value.Bytes);
            Assert.Equal(404, (await Assert.ThrowsAsync<ManagementException>(() => editor.ReadPhoto(-1, vehicle, default))).Status);
            var before = await Read(editor, actor.Id, vehicle);
            Assert.Equal(400, (await Assert.ThrowsAsync<ManagementException>(() => editor.Save(actor.Id, vehicle, before with { Data = before.Data with { Name = "invalid" }, Photo = new("data:image/png;base64,???") }, default))).Status);
            Assert.Equal(prefix, (await Read(editor, actor.Id, vehicle)).Data.Name);
            await editor.Save(actor.Id, vehicle, before with { Photo = new(VehiclePhotoTests.Url(png)) }, default);
            Assert.False(await db.Images.AnyAsync(i => i.Id == photos[0]));
            photos.Add((await db.Vehicles.Where(v => v.Id == vehicle).Select(v => v.ImageViewId).SingleAsync())!.Value);
            Assert.Equal(409, (await Assert.ThrowsAsync<ManagementException>(() => editor.Save(actor.Id, vehicle, before, default))).Status);
            // Retain a shared image: replacement must never alter or delete another vehicle's photograph.
            var original = await db.Vehicles.Where(v => v.ImageViewId != null && v.Id != vehicle).Select(v => v.ImageViewId).FirstAsync();
            await db.Vehicles.Where(v => v.Id == vehicle).ExecuteUpdateAsync(s => s.SetProperty(v => v.ImageViewId, original));
            var current = await Read(editor, actor.Id, vehicle);
            await editor.Save(actor.Id, vehicle, current with { Photo = new(null, true) }, default);
            Assert.True(await db.Images.AnyAsync(i => i.Id == original));
            Assert.Null(await editor.ReadPhoto(actor.Id, vehicle, default));
            // History is routed into the restored legacy partition, not a new schema or a production database.
            await db.Database.ExecuteSqlAsync($"INSERT INTO public.position (time,mobile_id,state,distance,digital_im,digital_is,digital_os,analog_is1,analog_is2,analog_is3) VALUES ('2001-12-15'::timestamp,{vehicle},0,0,0,0,0,0,0,0)");
            await db.Database.ExecuteSqlAsync($"INSERT INTO public.vehicle_group_link(vehicle_id,group_id) VALUES ({vehicle},{group})");
            var stale = Version(await editor.Deletion(actor.Id, vehicle, false, default));
            await db.Database.ExecuteSqlAsync($"DELETE FROM public.vehicle_group_visibility WHERE user_id={actor.Id} AND vehicle_group_id={group}");
            Assert.Equal(403, (await Assert.ThrowsAsync<ManagementException>(() => editor.Delete(actor.Id, vehicle, false, stale, default))).Status);
            var groupVersion = Version(await editor.Deletion(admin, group, true, default));
            await editor.Delete(admin, group, true, groupVersion, default);
            Assert.True(await db.Vehicles.AnyAsync(v => v.Id == vehicle));
            Assert.Equal(409, (await Assert.ThrowsAsync<ManagementException>(() => editor.Delete(actor.Id, vehicle, false, stale, default))).Status);
            await editor.Delete(actor.Id, vehicle, false, Version(await editor.Deletion(actor.Id, vehicle, false, default)), default);
            Assert.False(await db.Vehicles.AnyAsync(v => v.Id == vehicle));
            Assert.False(await db.VehicleVisibilities.AnyAsync(v => v.VehicleId == vehicle));
            Assert.Equal(1, await db.Database.SqlQuery<int>($"SELECT count(*)::integer AS \"Value\" FROM public.position_y2001m12 WHERE mobile_id={vehicle}").SingleAsync());
            Assert.True(await db.Modules.AnyAsync(m => m.Id == module));
        }
        finally
        {
            if (vehicle != 0) {
                await db.Database.ExecuteSqlAsync($"DELETE FROM public.position_y2001m12 WHERE mobile_id={vehicle}");
                await db.Database.ExecuteSqlAsync($"DELETE FROM ONLY public.vehicle WHERE id={vehicle}");
            }
            if (group != 0) await db.VehicleGroups.Where(g => g.Id == group).ExecuteDeleteAsync();
            if (actor != null) await db.Principals.Where(p => p.Id == actor.Id).ExecuteDeleteAsync();
            await db.Images.Where(i => photos.Contains(i.Id) && !db.Vehicles.Any(v => v.ImageViewId == i.Id)).ExecuteDeleteAsync();
            await db.UserGroups.Where(g => g.Id == profile.Id).ExecuteDeleteAsync();
        }
    }
}
