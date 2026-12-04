using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using TrackNet.Api.Modules;
using TrackNet.Api.Users;
using TrackNet.Api.Vehicles;
using TrackNet.Data;
using TrackNet.Data.Entities;
using Xunit;

namespace TrackNet.Api.Tests;

[Collection("Database")]
public sealed class ModuleManagementTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static JsonElement Element(object value) => JsonSerializer.SerializeToElement(value, Json);
    private static string Version(object value) => Element(value).GetProperty("version").GetString()!;
    private static async Task<ModuleUpdate> Read(ModuleManagement service, int actor, int id)
    { var value = Element(await service.Read(actor, id, default)); return new(value.GetProperty("data").Deserialize<ModuleFields>(Json)!, Version(value)); }

    private static async Task<int> Register(TrackNetDbContext db, string serial, string? imei, int? vehicle, string? manufacturer = null, string? deviceName = null)
    {
        var id = (await db.Database.SqlQuery<int>($"""INSERT INTO public.module(serial_no,imei,state,manufacturer,device_name) VALUES ({serial},{imei},false,{manufacturer},{deviceName}) RETURNING id AS "Value" """).ToArrayAsync()).Single();
        if (vehicle.HasValue) await db.Vehicles.Where(v=>v.Id==vehicle).ExecuteUpdateAsync(s=>s.SetProperty(v=>v.ModuleId,(int?)id));
        return id;
    }

    [RestoredDatabaseFact]
    public async Task ListAndReadSupportLegacyModuleSchema()
    {
        await using var db = new TrackNetDbContext(new DbContextOptionsBuilder<TrackNetDbContext>().UseNpgsql(Environment.GetEnvironmentVariable("TRACKNET_TEST_CONNECTION")).Options);
        var actor = await db.Principals.Where(p => p.Enabled && p.Group != null && p.Group.System).Select(p => p.Id).FirstAsync();
        var service = new ModuleManagement(db, new VehicleReader(db), new EphemeralDataProtectionProvider());
        var result = Element(await service.List(actor, default));
        Assert.Equal(await db.Modules.CountAsync(), result.GetProperty("items").GetArrayLength());
        foreach (var item in result.GetProperty("items").EnumerateArray().Take(1))
        {
            var card = Element(await service.Read(actor, item.GetProperty("id").GetInt32(), default));
            Assert.Equal(item.GetProperty("serialNo").GetString(), card.GetProperty("data").GetProperty("serialNo").GetString());
        }
    }

    [ManagementDatabaseFact]
    public async Task DeviceDetailsRoundTripAndDetectConcurrentEdits()
    {
        await using var db = new TrackNetDbContext(new DbContextOptionsBuilder<TrackNetDbContext>().UseNpgsql(Environment.GetEnvironmentVariable("TRACKNET_TEST_CONNECTION")).Options);
        var actor = await db.Principals.Where(p => p.Enabled && p.Group != null && p.Group.System).Select(p => p.Id).FirstAsync();
        var service = new ModuleManagement(db, new VehicleReader(db), new EphemeralDataProtectionProvider());
        var draft = await Read(service, actor, 0);
        var id = await Register(db, "device-test-" + Guid.NewGuid().ToString("N"), null, null, "Teltonika", "FMB920 v2");
        try
        {
            var edit = await Read(service, actor, id);
            Assert.Equal("Teltonika", edit.Data.Manufacturer);
            Assert.Equal("FMB920 v2", edit.Data.DeviceName);
            Assert.Equal(400, (await Assert.ThrowsAsync<ManagementException>(() => service.Save(actor, id, edit with { Data = edit.Data with { DeviceName = "FMB920 v3" } }, default))).Status);
            await service.Save(actor, id, edit with { Data = edit.Data with { AcceptData = false } }, default);
            Assert.Equal(409, (await Assert.ThrowsAsync<ManagementException>(() => service.Save(actor, id, edit, default))).Status);
            var row = Element(await service.List(actor, default)).GetProperty("items").EnumerateArray().Single(x => x.GetProperty("id").GetInt32() == id);
            Assert.Equal("FMB920 v2", row.GetProperty("deviceName").GetString());
            var current = await Read(service, actor, id);
            Assert.Equal(400, (await Assert.ThrowsAsync<ManagementException>(() => service.Save(actor, id, current with { Data = current.Data with { Manufacturer = new string('x', 201) } }, default))).Status);
        }
        finally { await db.Modules.Where(m => m.Id == id).ExecuteDeleteAsync(); }
    }

    [ManagementDatabaseFact]
    public async Task ModulesEnforceVisibilityAssignmentsConflictsAndPreserveTelemetry()
    {
        await using var db = new TrackNetDbContext(new DbContextOptionsBuilder<TrackNetDbContext>().UseNpgsql(Environment.GetEnvironmentVariable("TRACKNET_TEST_CONNECTION")).Options);
        var prefix = "module-test-" + Guid.NewGuid().ToString("N");
        var profile = new UserGroup { Name = prefix, Rights = "{}", System = false };
        var first = new Vehicle { Name = prefix + "-visible", ImageId = 1, Latitude = 50, Speed = 17 };
        var second = new Vehicle { Name = prefix + "-hidden", ImageId = 1 };
        db.AddRange(profile, first, second); await db.SaveChangesAsync();
        Principal? actor = null; var ids = new List<int>();
        var parentId = 0;
        try
        {
            actor = new Principal { Username = prefix, Password = "!oidc:test", Enabled = true, Firstname = "", Lastname = "", Email = "", GroupId = profile.Id,
                AuthorityId = await db.UserAuthorities.Where(a => a.Name == "ROLE_ADMIN").Select(a => a.Id).FirstAsync() };
            db.Add(actor); await db.SaveChangesAsync();
            await db.Database.ExecuteSqlAsync($"INSERT INTO public.vehicle_visibility(user_id,vehicle_id) VALUES ({actor.Id},{first.Id})");
            var admin = await db.Principals.Where(p => p.Enabled && p.Group != null && p.Group.System).Select(p => p.Id).FirstAsync();
            var reader = new VehicleReader(db); var protection = new EphemeralDataProtectionProvider();
            var service = new ModuleManagement(db, reader, protection);
            var vehicleEditor = new VehicleEditor(db, reader, protection);
            var draft = await Read(service, admin, 0);
            Assert.Equal(403, (await Assert.ThrowsAsync<ManagementException>(() => service.Read(actor.Id, 0, default))).Status);
            Assert.Equal(403, (await Assert.ThrowsAsync<ManagementException>(() => service.Save(actor.Id, 0, draft, default))).Status);
            var id = await Register(db, prefix, null, first.Id); ids.Add(id);
            Assert.Equal(id, await db.Vehicles.Where(v => v.Id == first.Id).Select(v => v.ModuleId).SingleAsync());
            var visible = Element(await service.List(actor.Id, default));
            Assert.False(visible.GetProperty("canManage").GetBoolean());
            Assert.Equal(id, Assert.Single(visible.GetProperty("items").EnumerateArray()).GetProperty("id").GetInt32());
            Assert.Equal(403, (await Assert.ThrowsAsync<ManagementException>(() => service.Delete(actor.Id, id, "", default))).Status);
            await service.Deletion(admin, id, default);
            Assert.Equal(400, (await Assert.ThrowsAsync<ManagementException>(() => service.Save(admin, 0, draft with { Data = new(prefix.ToUpperInvariant(), null, null) }, default))).Status);
            Assert.Equal(400, (await Assert.ThrowsAsync<ManagementException>(() => service.Save(admin, 0, draft with { Data = new(prefix + "bad", "invalid-imei", null) }, default))).Status);
            var other = await Register(db, prefix + "other", "123456789012345", second.Id); ids.Add(other);
            var edit = await Read(service, admin, id);
            Assert.Equal(409, (await Assert.ThrowsAsync<ManagementException>(() => service.Save(admin, id, edit with { Data = edit.Data with { VehicleId = second.Id } }, default))).Status);
            Assert.Equal(400, (await Assert.ThrowsAsync<ManagementException>(() => service.Save(admin, id, edit with { Data = edit.Data with { Imei = "123456789012345" } }, default))).Status);
            var time = new DateTime(2024, 6, 24, 12, 0, 0, DateTimeKind.Unspecified);
            await db.Modules.Where(m => m.Id == id).ExecuteUpdateAsync(s => s.SetProperty(m => m.State, true).SetProperty(m => m.UpdateTime, time).SetProperty(m => m.SwitchTime, time).SetProperty(m => m.Version, "firmware-test"));
            await service.Save(admin, id, edit with { Data = edit.Data with { AcceptData = false } }, default);
            var saved = await db.Modules.AsNoTracking().Where(m => m.Id == id).Select(m => new { m.State, m.UpdateTime, m.SwitchTime, m.Version }).SingleAsync();
            Assert.True(saved.State); Assert.Equal(time, saved.UpdateTime); Assert.Equal(time, saved.SwitchTime); Assert.Equal("firmware-test", saved.Version);
            Assert.Equal(17, await db.Vehicles.Where(v => v.Id == first.Id).Select(v => v.Speed).SingleAsync());
            Assert.Equal(409, (await Assert.ThrowsAsync<ManagementException>(() => service.Save(admin, id, edit, default))).Status);
            edit = await Read(service, admin, id);
            await service.Save(admin, id, edit with { Data = edit.Data with { VehicleId = null } }, default);
            Assert.Empty(Element(await service.List(actor.Id, default)).GetProperty("items").EnumerateArray());
            var deletion = Version(await service.Deletion(admin, id, default));
            edit = await Read(service, admin, id);
            await service.Save(admin, id, edit with { Data = edit.Data with { VehicleId = first.Id } }, default);
            Assert.Equal(409, (await Assert.ThrowsAsync<ManagementException>(() => service.Delete(admin, id, deletion, default))).Status);
            // Changes through the vehicle editor invalidate an open module form, and vice versa.
            edit = await Read(service, admin, id);
            var vehicleCard = Element(await vehicleEditor.Read(admin, first.Id, default));
            var vehicleUpdate = new VehicleUpdate(vehicleCard.GetProperty("data").Deserialize<VehicleFields>(Json)!, Version(vehicleCard));
            await vehicleEditor.Save(admin, first.Id, vehicleUpdate with { Data = vehicleUpdate.Data with { ModuleId = null } }, default);
            Assert.Equal(409, (await Assert.ThrowsAsync<ManagementException>(() => service.Save(admin, id, edit, default))).Status);
            // Parent mobile references are not visible in EF Vehicles but must block deletion and assignment.
            parentId = await db.Database.SqlQuery<int>($"INSERT INTO public.mobile(name,module_id) VALUES ({prefix},{id}) RETURNING id AS \"Value\"").AsAsyncEnumerable().SingleAsync();
            Assert.Equal(409, (await Assert.ThrowsAsync<ManagementException>(() => service.Deletion(admin, id, default))).Status);
            var currentVehicle = Element(await vehicleEditor.Read(admin, first.Id, default));
            Assert.DoesNotContain(currentVehicle.GetProperty("modules").EnumerateArray(), m => m.GetProperty("id").GetInt32() == id);
            await db.Database.ExecuteSqlAsync($"DELETE FROM ONLY public.mobile WHERE id={parentId}"); parentId = 0;
            await service.Delete(admin, id, Version(await service.Deletion(admin, id, default)), default);
            Assert.False(await db.Modules.AnyAsync(m => m.Id == id));
            Assert.True(await db.Vehicles.AnyAsync(v => v.Id == first.Id));
        }
        finally
        {
            if (parentId != 0) await db.Database.ExecuteSqlAsync($"DELETE FROM ONLY public.mobile WHERE id={parentId}");
            await db.Vehicles.Where(v => v.Id == first.Id || v.Id == second.Id).ExecuteDeleteAsync();
            await db.Modules.Where(m => ids.Contains(m.Id)).ExecuteDeleteAsync();
            if (actor != null) await db.Principals.Where(p => p.Id == actor.Id).ExecuteDeleteAsync();
            await db.UserGroups.Where(g => g.Id == profile.Id).ExecuteDeleteAsync();
        }
    }
}
