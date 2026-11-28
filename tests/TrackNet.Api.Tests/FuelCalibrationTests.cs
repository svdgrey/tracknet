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
            var history = new FuelHistory(db,service);
            Assert.Equal(30,Assert.Single((await history.Read(actor.Id,vehicle.Id,201,"2001-12-15","2001-12-15",default)).Points).Litres);
            var missing="{\"Values\":[]}"; var invalid="{\"Values\":[{\"Id\":201,\"Hex\":\"FFFF\"}]}";
            await db.Database.ExecuteSqlAsync($"INSERT INTO public.tracknet_gps_io(mobile_id,time,source,payload) VALUES ({vehicle.Id},'2001-12-15 12:00','teltonika',CAST({missing} AS jsonb)),({vehicle.Id},'2001-12-15 18:00','teltonika',CAST({invalid} AS jsonb)),({vehicle.Id},'2001-12-16','teltonika',CAST({payload} AS jsonb)),({vehicle.Id},'2001-12-17','teltonika',CAST({payload} AS jsonb))");
            var day=await history.Read(actor.Id,vehicle.Id,null,"2001-12-15","2001-12-15",default);
            Assert.Equal(3,day.Points.Length); Assert.Equal("missing",day.Points[1].Status); Assert.Null(day.Points[1].Litres); Assert.Equal("out-of-range",day.Points[2].Status);
            Assert.Equal(4,(await history.Read(actor.Id,vehicle.Id,201,"2001-12-15","2001-12-16",default)).Points.Length);
            Assert.Empty((await history.Read(actor.Id,vehicle.Id,201,"2001-12-14","2001-12-14",default)).Points);
            Assert.Equal(422,(await Assert.ThrowsAsync<ManagementException>(()=>history.Read(actor.Id,vehicle.Id,999,"2001-12-15","2001-12-15",default))).Status);
            await db.Database.ExecuteSqlAsync($"INSERT INTO public.tracknet_gps_io(mobile_id,time,source,payload) SELECT {vehicle.Id},TIMESTAMP '2001-12-18' + n * interval '1 second','teltonika',CAST({payload} AS jsonb) FROM generate_series(0,20000) n");
            Assert.Equal(422,(await Assert.ThrowsAsync<ManagementException>(()=>history.Read(actor.Id,vehicle.Id,201,"2001-12-18","2001-12-18",default))).Status);
            var high="{\"Values\":[{\"Id\":201,\"Hex\":\"05DC\"}]}";
            await db.Database.ExecuteSqlAsync($"INSERT INTO public.tracknet_gps_io(mobile_id,time,source,payload) SELECT {vehicle.Id},TIMESTAMP '2001-12-19' + n * interval '1 minute','teltonika',CASE WHEN n<3 THEN CAST({payload} AS jsonb) ELSE CAST({high} AS jsonb) END FROM generate_series(0,5) n");
            var eventResult=await history.Read(actor.Id,vehicle.Id,201,"2001-12-19","2001-12-19",default,40);
            Assert.Equal(50,Assert.Single(eventResult.Events).Litres);
            Assert.Empty((await history.Read(actor.Id,vehicle.Id,201,"2001-12-19","2001-12-19",default,60)).Events);
            var cleared=await service.Save(actor.Id,vehicle.Id,new(saved.Version,[]),default);
            Assert.Equal("unknown",Assert.Single((await sensor.Read(actor.Id,vehicle.Id,default)).Sensors).Status);
            saved=await service.Save(actor.Id,vehicle.Id,new(cleared.Version,[Curve]),default);
            await db.Vehicles.Where(v=>v.Id==vehicle.Id).ExecuteUpdateAsync(s=>s.SetProperty(v=>v.ModuleId,(int?)null));
            Assert.Empty((await service.Read(actor.Id,vehicle.Id,default)).Curves);
            Assert.Equal(422,(await Assert.ThrowsAsync<ManagementException>(()=>history.Read(actor.Id,vehicle.Id,201,"2001-12-15","2001-12-15",default))).Status);
            Assert.Equal("unknown",Assert.Single((await sensor.Read(actor.Id,vehicle.Id,default)).Sensors).Status);
            Assert.Equal(409,(await Assert.ThrowsAsync<ManagementException>(()=>service.Save(actor.Id,vehicle.Id,new(saved.Version,[Curve]),default))).Status);
            await db.Database.ExecuteSqlAsync($"DELETE FROM public.vehicle_visibility WHERE user_id={actor.Id}");
            Assert.Equal(404,(await Assert.ThrowsAsync<ManagementException>(()=>service.Save(actor.Id,vehicle.Id,new(saved.Version,[]),default))).Status);
            Assert.Equal(404,(await Assert.ThrowsAsync<ManagementException>(()=>history.Read(actor.Id,vehicle.Id,201,"2001-12-15","2001-12-15",default))).Status);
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
