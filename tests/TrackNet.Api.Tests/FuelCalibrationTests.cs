using Microsoft.EntityFrameworkCore;
using TrackNet.Api.Monitoring;
using TrackNet.Api.Users;
using TrackNet.Api.Vehicles;
using TrackNet.Data;
using TrackNet.Data.Entities;
using Xunit;

namespace TrackNet.Api.Tests;

[Collection("Database")]
public sealed class FuelCalibrationTests
{
    private static FuelCurve Curve => new(201,"Бак","int16",[new(0,0),new(1000,60),new(2000,100)]);
    [Theory]
    [InlineData("0000",0)] [InlineData("01F4",30)] [InlineData("03E8",60)] [InlineData("05DC",80)] [InlineData("07D0",100)]
    public void InterpolatesWithoutChangingRaw(string hex, int litres)
    {
        FuelCalibration.Validate([Curve]);
        var result=FuelCalibration.Convert(Curve,TeltonikaSensors.Decode(201,hex));
        Assert.Equal(litres,result.Value); Assert.Equal("л",result.Unit); Assert.Equal(hex,result.Raw);
    }
    [Theory]
    [InlineData("FFFF","out-of-range")] [InlineData("07D1","out-of-range")] [InlineData("00","invalid")]
    public void NeverExtrapolatesOrTreatsLlsErrorsAsFuel(string hex,string status)
    {
        var result=FuelCalibration.Convert(Curve,TeltonikaSensors.Decode(201,hex));
        Assert.Null(result.Value); Assert.Equal(status,result.Status);
    }
    [Fact]
    public void SupportsDecreasingSensorsAndRejectsAmbiguousTables()
    {
        var curve=Curve with {Points=[new(0,100),new(1000,0)]}; FuelCalibration.Validate([curve]);
        Assert.Equal(50,FuelCalibration.Convert(curve,TeltonikaSensors.Decode(201,"01F4")).Value);
        foreach(var points in new FuelPoint[][] { [new(0,0)], [new(0,0),new(0,100)], [new(1000,0),new(0,100)], [new(0,0),new(100,50),new(200,20)], [new(0,0),new(100,0)], [new(-1,0),new(100,50)], [new(0,0),new(32768,50)] })
            Assert.Equal(400,Assert.Throws<ManagementException>(()=>FuelCalibration.Validate([Curve with {Points=points}])).Status);
        Assert.Throws<ManagementException>(()=>FuelCalibration.Validate([Curve,Curve]));
    }
    [ManagementDatabaseFact]
    public async Task CalibrationPersistsChecksVisibilityVersionsAndModuleAssignment()
    {
        await using var db=new TrackNetDbContext(new DbContextOptionsBuilder<TrackNetDbContext>().UseNpgsql(Environment.GetEnvironmentVariable("TRACKNET_TEST_CONNECTION")).Options);
        var name="fuel-"+Guid.NewGuid().ToString("N");
        var group=new UserGroup{Name=name,Rights="{}",System=false}; var module=new Module{Imei=name};
        db.AddRange(group,module); await db.SaveChangesAsync();
        var vehicle=new Vehicle{Name=name,ImageId=1,ModuleId=module.Id};
        var actor=new Principal{Username=name,Password="!test",Enabled=true,Firstname="",Lastname="",Email="",GroupId=group.Id,AuthorityId=await db.UserAuthorities.Select(a=>a.Id).FirstAsync()};
        db.AddRange(vehicle,actor); await db.SaveChangesAsync();
        try
        {
            var service=new FuelCalibration(db,new VehicleReader(db));
            Assert.Equal(404,(await Assert.ThrowsAsync<ManagementException>(()=>service.Read(actor.Id,vehicle.Id,default))).Status);
            await db.Database.ExecuteSqlAsync($"INSERT INTO public.vehicle_visibility(user_id,vehicle_id) VALUES ({actor.Id},{vehicle.Id})");
            var initial=await service.Read(actor.Id,vehicle.Id,default);
            var saved=await service.Save(actor.Id,vehicle.Id,new(initial.Version,[Curve]),default);
            Assert.NotEqual(initial.Version,saved.Version);
            Assert.Equal(409,(await Assert.ThrowsAsync<ManagementException>(()=>service.Save(actor.Id,vehicle.Id,new(initial.Version,[]),default))).Status);
            Assert.Equal(30,Assert.Single(await service.Apply(actor.Id,vehicle.Id,[TeltonikaSensors.Decode(201,"01F4")],default)).Value);
            var payload="{\"Values\":[{\"Id\":201,\"Hex\":\"01F4\"}]}";
            await db.Database.ExecuteSqlAsync($"INSERT INTO public.tracknet_gps_io(mobile_id,time,source,payload) VALUES ({vehicle.Id},'2001-12-15','teltonika',CAST({payload} AS jsonb))");
            var sensor=new SensorReader(db,new VehicleReader(db));
            Assert.Equal(30,Assert.Single((await sensor.Read(actor.Id,vehicle.Id,default)).Sensors).Value);
            var cleared=await service.Save(actor.Id,vehicle.Id,new(saved.Version,[]),default);
            Assert.Equal("unknown",Assert.Single((await sensor.Read(actor.Id,vehicle.Id,default)).Sensors).Status);
            saved=await service.Save(actor.Id,vehicle.Id,new(cleared.Version,[Curve]),default);
            await db.Vehicles.Where(v=>v.Id==vehicle.Id).ExecuteUpdateAsync(s=>s.SetProperty(v=>v.ModuleId,(int?)null));
            Assert.Empty((await service.Read(actor.Id,vehicle.Id,default)).Curves);
            Assert.Equal("unknown",Assert.Single((await sensor.Read(actor.Id,vehicle.Id,default)).Sensors).Status);
            Assert.Equal(409,(await Assert.ThrowsAsync<ManagementException>(()=>service.Save(actor.Id,vehicle.Id,new(saved.Version,[Curve]),default))).Status);
            await db.Database.ExecuteSqlAsync($"DELETE FROM public.vehicle_visibility WHERE user_id={actor.Id}");
            Assert.Equal(404,(await Assert.ThrowsAsync<ManagementException>(()=>service.Save(actor.Id,vehicle.Id,new(saved.Version,[]),default))).Status);
        }
        finally
        {
            await db.Database.ExecuteSqlAsync($"DELETE FROM public.tracknet_fuel_calibration WHERE mobile_id={vehicle.Id}");
            await db.Database.ExecuteSqlAsync($"DELETE FROM public.tracknet_gps_io WHERE mobile_id={vehicle.Id}");
            await db.Database.ExecuteSqlAsync($"DELETE FROM public.vehicle_visibility WHERE user_id={actor.Id}");
            await db.Vehicles.Where(v=>v.Id==vehicle.Id).ExecuteDeleteAsync(); await db.Principals.Where(p=>p.Id==actor.Id).ExecuteDeleteAsync();
            await db.Modules.Where(m=>m.Id==module.Id).ExecuteDeleteAsync(); await db.UserGroups.Where(g=>g.Id==group.Id).ExecuteDeleteAsync();
        }
    }
}
