using System.Net;
using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TrackNet.Collectors.VitexProto2;
using TrackNet.Data;
using TrackNet.Data.Entities;
using TrackNet.Gps;
using Vitex.Protocol;
using Vitex.Transport;
using Xunit;

namespace TrackNet.Api.Tests;

[Collection("Database")]
public sealed class VitexCollectorTests
{
    private static readonly DateTimeOffset Start = new(2001,12,15,0,0,0,TimeSpan.Zero);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static Packet Position(byte number, DateTimeOffset time, float lat=50, byte? speed=20) => new(number,PacketFlags.WaitAnswer,[Blocks.Time(time),Blocks.Navigation(new(30,lat,10,90,8,speed)),Block.Word(0x29,100)]);

    [ManagementDatabaseFact]
    public async Task TcpRegistrationPersistsGpsBeforeAckAndDeduplicatesOnRestoredDatabase()
    {
        await using var db = new TrackNetDbContext(new DbContextOptionsBuilder<TrackNetDbContext>().UseNpgsql(Environment.GetEnvironmentVariable("TRACKNET_TEST_CONNECTION")).Options);
        await using var source = NpgsqlDataSource.Create(Environment.GetEnvironmentVariable("TRACKNET_TEST_CONNECTION")!);
        var uid=(uint)Random.Shared.Next(10000000,90000000); var module = new Module {Manufacturer="Vitex",DeviceName="02.021 (HW 1)",SerialNo=uid.ToString("D8"),Imei="vitex-test-"+Guid.NewGuid().ToString("N")};
        db.Add(module); await db.SaveChangesAsync(); var vehicle=new Vehicle {Name="vitex-ingestion-test-"+uid,ImageId=1,ModuleId=module.Id}; db.Add(vehicle); await db.SaveChangesAsync();
        using var stopping=new CancellationTokenSource(TimeSpan.FromSeconds(45));
        TcpListener? listener=null; Task? server=null; PacketConnection? client=null;
        try
        {
            var store=new PostgresGpsStore(source,TimeZoneInfo.Utc);
            if(int.TryParse(Environment.GetEnvironmentVariable("TRACKNET_TEST_VITEX_PORT"),out var port)) client=await PacketConnection.ConnectTcpAsync("127.0.0.1",port,ct:stopping.Token);
            else
            {
                listener=new(IPAddress.Loopback,0); listener.Start();
                server=Task.Run(async ()=>{ using var socket=await listener.AcceptTcpClientAsync(stopping.Token); try { await new VitexReceiver(store).Run(socket.GetStream(),stopping.Token); } catch(InvalidDataException){} },stopping.Token);
                client=await PacketConnection.ConnectTcpAsync("127.0.0.1",((IPEndPoint)listener.LocalEndpoint).Port,ct:stopping.Token);
            }
            var registration=new Packet(1,PacketFlags.WaitAnswer,[Blocks.Registration(new(uid,0x21,1,1,BehaviorFlags.NeedTime)),..Position(1,Start).Blocks]);
            await client.SendAsync(registration,Timeout); var auth=await client.ReceiveAsync(Timeout);
            Assert.Equal(AuthorizationResult.Accepted,Blocks.ReadAuthorization(auth.Blocks.Single(b=>b.Type==2)));
            Assert.Equal(1,await Count(db,vehicle.Id)); Assert.Equal(Start.DateTime,await db.Vehicles.Where(v=>v.Id==vehicle.Id).Select(v=>v.LatestPosTime).SingleAsync());
            await client.SendAsync(Position(2,Start),Timeout); Assert.Equal(2,(await client.ReceiveAsync(Timeout)).Number); Assert.Equal(1,await Count(db,vehicle.Id));
            await client.SendAsync(Position(3,Start.AddMinutes(2),speed:null),Timeout); var ack=await client.ReceiveAsync(Timeout); Assert.DoesNotContain(ack.Blocks,b=>b.Type==0x24);
            Assert.Null(await db.Vehicles.Where(v=>v.Id==vehicle.Id).Select(v=>v.Speed).SingleAsync());
            Assert.Equal(1,await Count(db,vehicle.Id)); // Missing speed produces IO only.
            await client.SendAsync(Position(4,Start.AddMinutes(1),50.003f),Timeout); await client.ReceiveAsync(Timeout);
            Assert.Equal(Start.AddMinutes(1).DateTime,await db.Vehicles.Where(v=>v.Id==vehicle.Id).Select(v=>v.LatestPosTime).SingleAsync());
            await client.SendAsync(new(5,PacketFlags.WaitAnswer,[Blocks.Navigation(new(30,50,10,90,8,20))]),Timeout); var invalid=await client.ReceiveAsync(Timeout);
            Assert.Equal(OperationError.Failed,Assert.Single(Blocks.ReadErrors(invalid.Blocks.Single(b=>b.Type==0x24))).Error); Assert.Equal(2,await Count(db,vehicle.Id));
            await client.SendAsync(new(6,PacketFlags.WaitAnswer,[Measurements.MeterLitres(2,42)]),Timeout); var unsupported=await client.ReceiveAsync(Timeout);
            Assert.Equal(new ErrorEntry(0x15,OperationError.Unsupported,2),Assert.Single(Blocks.ReadErrors(unsupported.Blocks.Single(b=>b.Type==0x24))));
            // A one-degree jump in a minute is acknowledged without moving the vehicle.
            await client.SendAsync(Position(8,Start.AddMinutes(2),51),Timeout);
            Assert.Equal(8,(await client.ReceiveAsync(Timeout)).Number);
            Assert.Equal(2,await Count(db,vehicle.Id));
            Assert.Equal(Start.AddMinutes(1).DateTime,await db.Vehicles.Where(v=>v.Id==vehicle.Id).Select(v=>v.LatestPosTime).SingleAsync());
            // Same legacy timestamp with different data must fail, never overwrite or acknowledge success.
            await client.SendAsync(Position(7,Start,50.5f),Timeout); await Assert.ThrowsAsync<EndOfStreamException>(()=>client.ReceiveAsync(Timeout));
            Assert.Equal(2,await Count(db,vehicle.Id));
            var identity=new GpsIdentity(IdentityKind.SerialNumber,module.SerialNo!); var binding=await store.Resolve(identity,default); Assert.NotNull(binding);
            await Assert.ThrowsAsync<InvalidDataException>(()=>store.Save(binding,[new(Start.AddSeconds(-1),50,30,90,8,20),new(Start,50.5m,30,90,8,20)],default));
            Assert.Equal(2,await Count(db,vehicle.Id)); // Earlier insert rolled back when the later record conflicted.
            var candidates = Enumerable.Range(0,4).Select(i=>new GpsRecord(Start.AddMinutes(3).AddSeconds(i),50.003m,30,90,8,0)).ToArray();
            Assert.Equal(0,await store.SaveWithCount(binding,candidates,default));
            var repeat=new GpsRecord(Start.AddMinutes(4),50,30,90,8,20,100);
            await Task.WhenAll(store.Save(binding,[repeat],default),store.Save(binding,[repeat],default));
            Assert.Equal(3,await Count(db,vehicle.Id));
            await db.Vehicles.Where(v=>v.Id==vehicle.Id).ExecuteUpdateAsync(s=>s.SetProperty(v=>v.ModuleId,(int?)null));
            await Assert.ThrowsAsync<InvalidDataException>(()=>store.Save(binding,[new(Start.AddMinutes(5),50,30,0,8,10)],default));
            Assert.Null((await store.Resolve(identity,default))!.VehicleId);
        }
        finally
        {
            if(client!=null) await client.DisposeAsync(); stopping.Cancel(); listener?.Stop();
            if(server!=null) { try { await server; } catch(Exception ex) when(ex is OperationCanceledException or IOException or SocketException){} }
            await db.Database.ExecuteSqlAsync($"DELETE FROM public.tracknet_gps_io WHERE mobile_id={vehicle.Id}");
            await db.Database.ExecuteSqlAsync($"DELETE FROM public.position WHERE mobile_id={vehicle.Id} AND time >= '2001-12-14' AND time < '2001-12-16'");
            await db.Vehicles.Where(v=>v.Id==vehicle.Id).ExecuteDeleteAsync(); await db.Modules.Where(m=>m.Id==module.Id).ExecuteDeleteAsync();
        }
    }
    private static Task<int> Count(TrackNetDbContext db,int id) => db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM public.position WHERE mobile_id={id} AND time >= '2001-12-14' AND time < '2001-12-16'").SingleAsync();
    [Fact]
    public async Task UnknownDeviceIsDeniedWithoutSaving()
    {
        var store=new FakeStore(); using var listener=new TcpListener(IPAddress.Loopback,0); listener.Start(); using var ct=new CancellationTokenSource(Timeout);
        var server=Task.Run(async ()=>{using var socket=await listener.AcceptTcpClientAsync(ct.Token); await new VitexReceiver(store).Run(socket.GetStream(),ct.Token);});
        await using var client=await PacketConnection.ConnectTcpAsync("127.0.0.1",((IPEndPoint)listener.LocalEndpoint).Port,ct:ct.Token);
        await client.SendAsync(new(1,PacketFlags.WaitAnswer,[Blocks.Registration(new(123,0x21,1,1,0))]),Timeout);
        Assert.Equal(AuthorizationResult.Denied,Blocks.ReadAuthorization((await client.ReceiveAsync(Timeout)).Blocks.Single(b=>b.Type==2))); await server;
    }
    private sealed class FakeStore : IGpsStore
    {
        public Task<GpsDevice?> Resolve(GpsIdentity identity,CancellationToken ct)=>Task.FromResult<GpsDevice?>(null);
        public Task Save(GpsDevice device,GpsRecord[] records,CancellationToken ct)=>throw new Exception("Unknown device must not save.");
    }
}
