#pragma warning disable EF1002 // Identifiers contain only a fixed prefix and a generated GUID; values are parameters.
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
public sealed class PositionDeletionTests
{
    private sealed class TestDb(DbContextOptions<TrackNetDbContext> options) : TrackNetDbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder builder)
        {
            base.OnModelCreating(builder);
            foreach (var entity in builder.Model.GetEntityTypes())
            {
                entity.SetIsTableExcludedFromMigrations(false);
                foreach(var property in entity.GetProperties())
                    if(property.GetDefaultValueSql()?.Contains("nextval") == true)
                    { property.SetDefaultValueSql(null); builder.Entity(entity.ClrType).Property(property.Name).UseIdentityByDefaultColumn(); }
            }
        }
    }

    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value,new JsonSerializerOptions(JsonSerializerDefaults.Web));
    [ManagementDatabaseFact]
    public async Task ConfirmationAssignmentAndVehicleIsolationAreEnforced()
    {
        var connection = new Npgsql.NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("TRACKNET_TEST_CONNECTION")) { Database = "tracknet_delete_test_" + Guid.NewGuid().ToString("N"), Pooling = false };
        await using var db=new TestDb(new DbContextOptionsBuilder<TrackNetDbContext>().UseNpgsql(connection.ConnectionString).Options);
        await db.Database.EnsureCreatedAsync();
        await db.Database.ExecuteSqlRawAsync("CREATE TABLE public.mobile(module_id integer); CREATE TABLE public.position(time timestamp, mobile_id integer,state integer,distance numeric,digital_im integer,digital_is integer,digital_os integer,analog_is1 numeric,analog_is2 numeric,analog_is3 numeric)");
        var group = new UserGroup { Name="test",System=true,Rights="{\"map\":{},\"vehicles\":{\"view\":true,\"delete\":true},\"users\":{}}" };
        var authority = new UserAuthority {Name="ROLE_ADMIN"};db.AddRange(group,authority);await db.SaveChangesAsync();
        var principal = new Principal {Username="test",Password="!test",Firstname="",Lastname="",Email="",Enabled=true,GroupId=group.Id,AuthorityId=authority.Id};db.Add(principal);await db.SaveChangesAsync();var actor=principal.Id;
        var prefix="position_delete_test_"+Guid.NewGuid().ToString("N");
        var first=new Vehicle{Name=prefix,ImageId=1};var other=new Vehicle{Name=prefix+"other",ImageId=1};db.AddRange(first,other);await db.SaveChangesAsync();
        var protection=new EphemeralDataProtectionProvider();var modules=new ModuleManagement(db,new VehicleReader(db),protection);var module=0;
        await db.Database.ExecuteSqlRawAsync($"CREATE TABLE public.{prefix} () INHERITS(public.position)");
        try{
            module=(await db.Database.SqlQuery<int>($"""INSERT INTO public.module(serial_no,state) VALUES ({prefix},false) RETURNING id AS "Value" """).ToArrayAsync()).Single();
            await db.Vehicles.Where(v=>v.Id==first.Id).ExecuteUpdateAsync(s=>s.SetProperty(v=>v.ModuleId,(int?)module));
            foreach(var id in new[]{first.Id,other.Id})await db.Database.ExecuteSqlRawAsync($"INSERT INTO public.{prefix}(time,mobile_id,state,distance,digital_im,digital_is,digital_os,analog_is1,analog_is2,analog_is3) VALUES ('2026-01-01',{{0}},0,0,0,0,0,0,0,0)",id);
            // Unassigned devices are accepted but never write GPS/IO; disabled devices are rejected.
            await using var source=Npgsql.NpgsqlDataSource.Create(connection.ConnectionString);
            var messages = new TrackNet.Gps.Messaging.PostgresDeviceMessageStore(source);
            await messages.Initialize(default);
            foreach (var vehicleId in new[] { first.Id, other.Id })
                await messages.Receive(new Vitex.Messages.DevicePacket(Guid.NewGuid(), "test/module/1", null, null, null,
                    [new Vitex.Messages.EventMessage(Guid.NewGuid(), "gps.position", JsonSerializer.SerializeToElement(new { vehicleId }))]), default);
            var gps=new TrackNet.Gps.PostgresGpsStore(source,TimeZoneInfo.Utc);
            var identity=new TrackNet.Gps.GpsIdentity(TrackNet.Gps.IdentityKind.SerialNumber,prefix);
            var bound=await gps.Resolve(identity,default);Assert.NotNull(bound);Assert.Equal(first.Id,bound.VehicleId);
            var moduleCard=Json(await modules.Read(actor,module,default));
            var fields=moduleCard.GetProperty("data").Deserialize<ModuleFields>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            var update=new ModuleUpdate(fields,moduleCard.GetProperty("version").GetString()!);
            Assert.Equal(400,(await Assert.ThrowsAsync<ManagementException>(()=>modules.Save(actor,module,update with{Data=fields with{Manufacturer="manual"}},default))).Status);
            await modules.Save(actor,module,update with{Data=fields with{VehicleId=null}},default);
            var detached=await gps.Resolve(identity,default);Assert.NotNull(detached);Assert.Null(detached.VehicleId);
            await gps.Save(detached,[new(DateTimeOffset.UtcNow,50,30,0,8,10)],default);
            Assert.Equal(2,await db.Database.SqlQuery<long>($"""SELECT count(*) AS "Value" FROM public.position""").SingleAsync());
            moduleCard=Json(await modules.Read(actor,module,default));
            update=new(fields with{VehicleId=null,AcceptData=false},moduleCard.GetProperty("version").GetString()!);
            await modules.Save(actor,module,update,default);Assert.Null(await gps.Resolve(identity,default));
            await Assert.ThrowsAsync<InvalidDataException>(()=>gps.Save(detached,[new(DateTimeOffset.UtcNow,50,30,0,8,10)],default));
            moduleCard=Json(await modules.Read(actor,module,default));
            await modules.Save(actor,module,new(fields,moduleCard.GetProperty("version").GetString()!),default);
            var service=new PositionDeletion(db,new VehicleReader(db),protection);
            var preview=Json(await service.Preview(actor,module,true,default));Assert.Equal(first.Id,preview.GetProperty("vehicleId").GetInt32());
            var request=new PositionDeleteRequest(preview.GetProperty("token").GetString()!,"DELETE",true);
            Assert.Equal(400,(await Assert.ThrowsAsync<ManagementException>(()=>service.Delete(actor,module,true,request with{Confirmation="delete"},default))).Status);
            Assert.Equal(400,(await Assert.ThrowsAsync<ManagementException>(()=>service.Delete(actor,module,true,request with{Acknowledge=false},default))).Status);
            Assert.Equal(403,(await Assert.ThrowsAsync<ManagementException>(()=>service.Preview(-1,first.Id,false,default))).Status);
            await db.Vehicles.Where(v=>v.Id==first.Id).ExecuteUpdateAsync(s=>s.SetProperty(v=>v.ModuleId,(int?)null));
            Assert.Equal(409,(await Assert.ThrowsAsync<ManagementException>(()=>service.Delete(actor,module,true,request,default))).Status);
            await db.Vehicles.Where(v=>v.Id==first.Id).ExecuteUpdateAsync(s=>s.SetProperty(v=>v.ModuleId,(int?)module));
            var result=Json(await service.Delete(actor,module,true,request,default));Assert.Equal(1,result.GetProperty("deleted").GetInt32());
            await using (var remaining = source.CreateCommand("SELECT count(*) FROM tracknet_device_inbox"))
                Assert.Equal(1L, await remaining.ExecuteScalarAsync());
            Assert.Equal(1,await db.Database.SqlQuery<long>($"""SELECT count(*) AS "Value" FROM public.position WHERE mobile_id={other.Id}""").SingleAsync());
            // Deleting a module detaches its vehicle without deleting the vehicle or its remaining history.
            await db.Vehicles.Where(v=>v.Id==first.Id).ExecuteUpdateAsync(s=>s.SetProperty(v=>v.ModuleId,(int?)null));
            await db.Vehicles.Where(v=>v.Id==other.Id).ExecuteUpdateAsync(s=>s.SetProperty(v=>v.ModuleId,(int?)module));
            var deletion=Json(await modules.Deletion(actor,module,default));await modules.Delete(actor,module,deletion.GetProperty("version").GetString()!,default);
            Assert.Null(await db.Vehicles.Where(v=>v.Id==other.Id).Select(v=>v.ModuleId).SingleAsync());
            Assert.Equal(1,await db.Database.SqlQuery<long>($"""SELECT count(*) AS "Value" FROM public.position WHERE mobile_id={other.Id}""").SingleAsync());
        }finally{
            await db.Database.ExecuteSqlRawAsync($"DROP TABLE public.{prefix}");
            await db.Vehicles.Where(v=>v.Id==first.Id||v.Id==other.Id).ExecuteDeleteAsync();
            if(module!=0)await db.Modules.Where(m=>m.Id==module).ExecuteDeleteAsync();
            await db.Database.EnsureDeletedAsync();
        }
    }
}
