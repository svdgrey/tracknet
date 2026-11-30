using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using TrackNet.Api.Monitoring;
using TrackNet.Api.Vehicles;
using TrackNet.Data;
using TrackNet.Data.Entities;
using Xunit;

namespace TrackNet.Api.Tests;

[Collection("Database")]
public sealed class VehicleVisibilityTests
{
    [ManagementDatabaseFact]
    public async Task VisibilityUnionsExplicitAndGroupGrantsWithoutLeakingGroupsOrDuplicatingRows()
    {
        await using var db = new TrackNetDbContext(new DbContextOptionsBuilder<TrackNetDbContext>()
            .UseNpgsql(Environment.GetEnvironmentVariable("TRACKNET_TEST_CONNECTION")).Options);
        // All fixtures and grants are rolled back. Existing vehicle data is never changed.
        await using var transaction = await db.Database.BeginTransactionAsync();
        var vehicles = await db.Vehicles.OrderBy(v => v.Id).Select(v => v.Id).Take(3).ToArrayAsync();
        Assert.Equal(3, vehicles.Length);
        var prefix = "visibility-" + Guid.NewGuid().ToString("N");
        var group = new UserGroup { Name = prefix, Rights = "{}", System = false, VehiclePattern = "{Name} / {License}" };
        var visible = new VehicleGroup { Name = prefix + "-visible" };
        var hidden = new VehicleGroup { Name = prefix + "-hidden" };
        var empty = new VehicleGroup { Name = prefix + "-empty" };
        db.AddRange(group, visible, hidden, empty);
        await db.SaveChangesAsync();
        var actor = new Principal { Username = prefix, Password = "!oidc:test", Firstname = "Test", Lastname = "Test", Email = "", Enabled = true,
            GroupId = group.Id, AuthorityId = await db.UserAuthorities.Where(a => a.Name == "ROLE_ADMIN").Select(a => a.Id).FirstAsync() };
        db.Add(actor); await db.SaveChangesAsync();
        var reader = new VehicleReader(db);
        Assert.Empty(await reader.List(actor.Id, null, default)); // ROLE_ADMIN alone does not bypass grants.
        Assert.Empty(await reader.Groups(actor.Id, default));
        for (var duplicate = 0; duplicate < 2; duplicate++)
        {
            await db.Database.ExecuteSqlAsync($"INSERT INTO public.vehicle_group_link (group_id,vehicle_id) VALUES ({visible.Id},{vehicles[0]})");
            await db.Database.ExecuteSqlAsync($"INSERT INTO public.vehicle_group_visibility (user_id,vehicle_group_id) VALUES ({actor.Id},{visible.Id})");
            await db.Database.ExecuteSqlAsync($"INSERT INTO public.vehicle_visibility (user_id,vehicle_id) VALUES ({actor.Id},{vehicles[0]}),({actor.Id},{vehicles[1]})");
        }
        await db.Database.ExecuteSqlAsync($"INSERT INTO public.vehicle_group_link (group_id,vehicle_id) VALUES ({hidden.Id},{vehicles[1]}),({hidden.Id},{vehicles[2]})");
        await db.Database.ExecuteSqlAsync($"INSERT INTO public.vehicle_group_visibility (user_id,vehicle_group_id) VALUES ({actor.Id},{empty.Id})");
        Assert.Equal(vehicles.Take(2).Order(), (await reader.List(actor.Id, null, default)).Select(v => v.Id).Order());
        var expectedSearch = await db.Vehicles.AsNoTracking().Where(v=>v.Id==vehicles[0]).SingleAsync();
        var searchRow = (await reader.List(actor.Id, visible.Id, default)).Single();
        Assert.Equal(expectedSearch.Vincode, searchRow.Vincode);
        Assert.Equal(expectedSearch.DriverFullname, searchRow.DriverFullname);
        Assert.Equal(expectedSearch.DriverPhone, searchRow.DriverPhone);

        Assert.Equal(new[] { visible.Id, empty.Id }.Order(), (await reader.Groups(actor.Id, default)).Select(g => g.Id).Order());
        Assert.Single(await reader.List(actor.Id, visible.Id, default));
        Assert.Empty(await reader.List(actor.Id, empty.Id, default));
        Assert.Empty(await reader.List(actor.Id, hidden.Id, default)); // Direct vehicle access must not expose its hidden group.
        Assert.Null(await reader.Find(actor.Id, vehicles[2], default));
        Assert.Null(await reader.Find(actor.Id, int.MaxValue, default));
        var monitoring = new MonitoringReader(db, reader);
        var map = JsonSerializer.SerializeToElement(await monitoring.Read(actor.Id, default), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal(vehicles.Take(2).Order(), map.GetProperty("vehicles").EnumerateArray().Select(v => v.GetProperty("id").GetInt32()).Order());
        foreach (var row in map.GetProperty("vehicles").EnumerateArray())
        {
            Assert.Equal(row.GetProperty("name").GetString() + " / " + row.GetProperty("licenseNo").GetString(), row.GetProperty("displayName").GetString());
            Assert.False(row.TryGetProperty("labelValues", out _));
        }
        Assert.Equal(new[] { visible.Id, empty.Id }.Order(), map.GetProperty("groups").EnumerateArray().Select(g => g.GetProperty("id").GetInt32()).Order());
        var link = Assert.Single(map.GetProperty("memberships").EnumerateArray());
        Assert.Equal(visible.Id, link.GetProperty("groupId").GetInt32());
        Assert.Equal(vehicles[0], link.GetProperty("vehicleId").GetInt32());
        await db.Database.ExecuteSqlAsync($"DELETE FROM public.vehicle_visibility WHERE user_id = {actor.Id}");
        Assert.Single(await reader.List(actor.Id, null, default));
        await db.Database.ExecuteSqlAsync($"DELETE FROM public.vehicle_group_visibility WHERE user_id = {actor.Id}");
        Assert.Empty(await reader.List(actor.Id, null, default));
        var revoked = JsonSerializer.SerializeToElement(await monitoring.Read(actor.Id, default), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Empty(revoked.GetProperty("vehicles").EnumerateArray());
        Assert.Empty(revoked.GetProperty("memberships").EnumerateArray());
        Assert.Equal(await db.Geozones.CountAsync(), revoked.GetProperty("geozones").GetArrayLength()); // Shared zones do not depend on transport grants.
        group.System = true; await db.SaveChangesAsync();
        Assert.Equal(await db.Vehicles.CountAsync(), (await reader.List(actor.Id, null, default)).Length);
        Assert.Equal(await db.VehicleGroups.CountAsync(), (await reader.Groups(actor.Id, default)).Length);
        var ungrouped = await db.Vehicles.Where(v => !db.VehicleGroupLinks.Any(link => link.VehicleId == v.Id)).Select(v => v.Id).FirstAsync();
        Assert.NotNull(await reader.Find(actor.Id, ungrouped, default));
        await transaction.RollbackAsync();
    }
}
