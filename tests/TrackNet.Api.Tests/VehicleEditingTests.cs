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
public sealed class VehicleEditingTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static async Task<VehicleUpdate> Read(VehicleEditor editor, int actor, int id)
    {
        var json = JsonSerializer.SerializeToElement(await editor.Read(actor, id, default), Json);
        return new(json.GetProperty("data").Deserialize<VehicleFields>(Json)!, json.GetProperty("version").GetString()!);
    }

    [ManagementDatabaseFact]
    public async Task EditingPreservesTelemetryAndHiddenGroupsAndRejectsStaleOrEscalatingUpdates()
    {
        await using var db = new TrackNetDbContext(new DbContextOptionsBuilder<TrackNetDbContext>()
            .UseNpgsql(Environment.GetEnvironmentVariable("TRACKNET_TEST_CONNECTION")).Options);
        var prefix = "editing-" + Guid.NewGuid().ToString("N");
        var vehicle = new Vehicle { Name = prefix, ImageId = 1, Latitude = 50, Longitude = 30, Speed = 32, Notes = "original", DriverWorkTime = "08:00-17:00" };
        var hiddenVehicle = new Vehicle { Name = prefix + "-hidden", ImageId = 1 };
        var profile = new UserGroup { Name = prefix, System = false, Rights = "{}" };
        var visible = new VehicleGroup { Name = prefix + "-visible" };
        var hidden = new VehicleGroup { Name = prefix + "-hidden" };
        Principal? actor = null;
        db.AddRange(vehicle, hiddenVehicle, profile, visible, hidden);
        await db.SaveChangesAsync();
        try
        {
            actor = new Principal { Username = prefix, Password = "!oidc:test", Enabled = true, Firstname = "", Lastname = "", Email = "", GroupId = profile.Id,
                AuthorityId = await db.UserAuthorities.Where(a => a.Name == "ROLE_ADMIN").Select(a => a.Id).FirstAsync() };
            db.Add(actor); await db.SaveChangesAsync();
            await db.Database.ExecuteSqlAsync($"INSERT INTO public.vehicle_group_link (vehicle_id,group_id) VALUES ({vehicle.Id},{visible.Id}),({vehicle.Id},{hidden.Id})");
            await db.Database.ExecuteSqlAsync($"INSERT INTO public.vehicle_group_visibility (user_id,vehicle_group_id) VALUES ({actor.Id},{visible.Id})");
            var admin = await db.Principals.Where(p => p.Enabled && p.Group != null && p.Group.System).Select(p => p.Id).FirstAsync();
            var editor = new VehicleEditor(db, new VehicleReader(db), new EphemeralDataProtectionProvider());
            var first = await Read(editor, actor.Id, vehicle.Id);
            Assert.Equal([visible.Id], first.Data.GroupIds);
            Assert.Equal(404, (await Assert.ThrowsAsync<ManagementException>(() => editor.Read(actor.Id, hiddenVehicle.Id, default))).Status);
            Assert.Equal(404, (await Assert.ThrowsAsync<ManagementException>(() => editor.ReadGroup(actor.Id, hidden.Id, default))).Status);
            Assert.Equal(403, (await Assert.ThrowsAsync<ManagementException>(() => editor.Save(actor.Id, vehicle.Id,
                first with { Data = first.Data with { GroupIds = [hidden.Id] } }, default))).Status);
            var module = await db.Modules.Select(m => m.Id).FirstAsync();
            Assert.Equal(403, (await Assert.ThrowsAsync<ManagementException>(() => editor.Save(actor.Id, vehicle.Id,
                first with { Data = first.Data with { ModuleId = module } }, default))).Status);
            Assert.Equal(409, (await Assert.ThrowsAsync<ManagementException>(() => editor.Save(admin, vehicle.Id, first, default))).Status);
            var changed = first with { Data = first.Data with { Name = prefix + "-edited", Notes = "updated", DriverWorkTime = "22:00-06:00+1" } };
            await editor.Save(actor.Id, vehicle.Id, changed, default);
            var saved = await db.Vehicles.AsNoTracking().SingleAsync(v => v.Id == vehicle.Id);
            Assert.Equal(50m, saved.Latitude); Assert.Equal(30m, saved.Longitude); Assert.Equal(32, saved.Speed);
            Assert.Equal("22:00-06:00+1", saved.DriverWorkTime);
            Assert.Equal(2, await db.VehicleGroupLinks.CountAsync(l => l.VehicleId == vehicle.Id));
            Assert.Equal(409, (await Assert.ThrowsAsync<ManagementException>(() => editor.Save(actor.Id, vehicle.Id, first, default))).Status);
            var current = await Read(editor, actor.Id, vehicle.Id);
            await db.Vehicles.Where(v => v.Id == vehicle.Id).ExecuteUpdateAsync(s => s.SetProperty(v => v.Speed, 77));
            await editor.Save(actor.Id, vehicle.Id, current with { Data = current.Data with { Notes = "after GPS update" } }, default);
            Assert.Equal(77, await db.Vehicles.Where(v => v.Id == vehicle.Id).Select(v => v.Speed).SingleAsync());
            current = await Read(editor, admin, vehicle.Id);
            var wrongKind = await db.Catalogs.Where(c => c.CatalogName.Name != "brand").Select(c => c.Id).FirstAsync();
            Assert.Equal(400, (await Assert.ThrowsAsync<ManagementException>(() => editor.Save(admin, vehicle.Id,
                current with { Data = current.Data with { BrandId = wrongKind } }, default))).Status);
            Assert.Equal(400, (await Assert.ThrowsAsync<ManagementException>(() => editor.Save(admin, vehicle.Id,
                current with { Data = current.Data with { DriverWorkTime = "99:99-25:00" } }, default))).Status);
            var occupiedModule = await db.Vehicles.Where(v => v.ModuleId != null).Select(v => v.ModuleId).FirstAsync();
            Assert.Equal(409, (await Assert.ThrowsAsync<ManagementException>(() => editor.Save(admin, vehicle.Id,
                current with { Data = current.Data with { ModuleId = occupiedModule } }, default))).Status);
            await editor.Save(admin, vehicle.Id, current with { Data = current.Data with { GroupIds = [hidden.Id] } }, default);
            Assert.Equal(404, (await Assert.ThrowsAsync<ManagementException>(() => editor.Read(actor.Id, vehicle.Id, default))).Status);
            var group = JsonSerializer.SerializeToElement(await editor.ReadGroup(admin, hidden.Id, default), Json);
            var update = new VehicleGroupUpdate(prefix + "-renamed", group.GetProperty("version").GetString()!);
            await editor.SaveGroup(admin, hidden.Id, update, default);
            Assert.Equal(1, await db.VehicleGroupLinks.CountAsync(l => l.GroupId == hidden.Id));
            Assert.Equal(409, (await Assert.ThrowsAsync<ManagementException>(() => editor.SaveGroup(admin, hidden.Id, update, default))).Status);
        }
        finally
        {
            await db.Database.ExecuteSqlAsync($"DELETE FROM public.vehicle_group_link WHERE vehicle_id = {vehicle.Id} OR vehicle_id = {hiddenVehicle.Id}");
            if (actor is not null) await db.Principals.Where(p => p.Id == actor.Id).ExecuteDeleteAsync();
            await db.Vehicles.Where(v => v.Id == vehicle.Id || v.Id == hiddenVehicle.Id).ExecuteDeleteAsync();
            await db.VehicleGroups.Where(g => g.Id == visible.Id || g.Id == hidden.Id).ExecuteDeleteAsync();
            await db.UserGroups.Where(g => g.Id == profile.Id).ExecuteDeleteAsync();
        }
    }
}
