using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using TrackNet.Collectors.VitexLegacy;
using TrackNet.Gps;
using Xunit;
namespace TrackNet.Api.Tests;
public sealed class VitexLegacyTests
{
    [Theory]
    [InlineData(1, 0)]
    [InlineData(4, 0)]
    [InlineData(1, 7)]
    [InlineData(4, 7)]
    public void AckUsesOriginalFirstByteErrorSemantics(int length, byte error)
    {
        var payload = new byte[4 + length];
        BinaryPrimitives.WriteUInt32BigEndian(payload, 123);
        payload[4] = error;
        if (length == 4) { payload[5] = 1; payload[6] = 2; payload[7] = 3; }
        var frame = LegacyPacket.Frame(0, 0, payload);
        var packet = LegacyPacket.Decode(frame.AsSpan(3));
        Assert.Equal(123u, packet.Uid);
        Assert.Equal(length, packet.Payload.Length);
        Assert.Equal(error, packet.AcknowledgementError());
        frame[^1] ^= 1;
        Assert.Throws<InvalidDataException>(() => LegacyPacket.Decode(frame.AsSpan(3)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    public void UnsupportedAckSizesAreStillRejected(int length)
    {
        var payload = new byte[4 + length];
        BinaryPrimitives.WriteUInt32BigEndian(payload, 123);
        var frame = LegacyPacket.Frame(0, 0, payload);
        Assert.Throws<InvalidDataException>(() => LegacyPacket.Decode(frame.AsSpan(3)));
    }

    public static IEnumerable<object[]> Vectors => new[]{ "D7002880120000007B0220001A010203040513A600000BD6000028005A0801007B0703020B162101C869DD","D7002880120000007B0320001A0102030405424A000041F4000028005A0801007B0703020B162101C81034","D7002980120000007B0420001A0102030405424A000041F4000028005A0842F600000703020B162101C857B3" }.Select(x=>new object[]{x});
    [Theory, MemberData(nameof(Vectors))]
    public void DecodesLegacyVersions(string hex)
    {
        var frame=Convert.FromHexString(hex); var packet=LegacyPacket.Decode(frame.AsSpan(3));var p=packet.Position();
        Assert.Equal(123u,packet.Uid);Assert.Equal(50.5m,p.Latitude);Assert.Equal(30.5m,p.Longitude);
        Assert.Equal(new DateTimeOffset(2026,1,2,3,4,5,TimeSpan.Zero),p.Time);Assert.Equal(123,p.DistanceMeters);
        Assert.Equal(40,p.Speed);Assert.Equal(90,p.Direction);Assert.Equal(8,p.Satellites);
        Assert.Equal(new GpsLegacyInputs(8192,7,3,2,11,22,33),p.LegacyInputs);
        Assert.Equal("vitex-legacy",p.Telemetry!.Source);
        Assert.Equal((ushort)0x906e,LegacyPacket.Crc("123456789"u8));
    }
    [Theory, MemberData(nameof(Vectors))]
    public void RejectsCorruptionAndEveryTruncatedBody(string hex)
    {
        var body=Convert.FromHexString(hex)[3..];
        for(var length=0;length<body.Length;length++) {var truncated=body[..length];Assert.Throws<InvalidDataException>(()=>LegacyPacket.Decode(truncated));}
        body[10]^=1;Assert.Throws<InvalidDataException>(()=>LegacyPacket.Decode(body));
    }
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 90)]
    [InlineData(5, 330)]
    [InlineData(65535, 3932130)]
    public void ReceiveTimeoutFallsBackToFullSyncInterval(int minutes, int expected)
    {
        Assert.Equal(expected, new LegacyConfiguration(0, 0, 0, minutes, 0).PositionInactivitySeconds);
    }

    [Theory]
    [InlineData(0, 120, 150)]
    [InlineData(60, 0, 90)]
    [InlineData(60, 120, 150)]
    [InlineData(120, 60, 150)]
    [InlineData(65535, 65535, 65565)]
    public void ReceiveTimeoutUsesLongerEnabledPeriodRegardlessOfSync(int moving, int stopped, int expected)
    {
        foreach (var sync in new[] { 0, 1, 5 })
            Assert.Equal(expected, new LegacyConfiguration(0, moving, stopped, sync, 0).PositionInactivitySeconds);
    }

    [Fact]
    public async Task SilentDeviceTimesOutEvenWithSyncEnabled()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(42));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, stop.Token);
        using var socket = await listener.AcceptTcpClientAsync(stop.Token);
        var registry = new CollectorConnections();
        var session = new LegacySession(new Store(false, true), registry);
        var packet = ConfigurationFrame();
        var payload = packet.AsSpan(5, packet.Length - 7).ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(9 + 5), 1);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(9 + 7), 2);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(9 + 73), 1);
        await client.GetStream().WriteAsync(LegacyPacket.Frame(1, 13, payload), stop.Token);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var failure = await Assert.ThrowsAsync<IOException>(() => session.Run(socket.GetStream(), stop.Token));
        Assert.Contains("inactivity timeout", failure.Message);
        Assert.InRange(timer.Elapsed.TotalSeconds, 31.9, 38);
        Assert.Empty(registry.Snapshot());
    }

    [Fact]
    public void ParsesConfigurationTimeoutAndSync()
    {
        var payload=new byte[4+5+77];BinaryPrimitives.WriteUInt32BigEndian(payload,123);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(6),0x250);payload[8]=6;
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(9+5),60);BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(9+7),120);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(9+73),2);
        payload[9] = 15;
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(9+75),500);
        var packet=LegacyPacket.Decode(LegacyPacket.Frame(1,0x0d,payload).AsSpan(3));
        Assert.Equal((150,110),packet.Configuration());
        Assert.Equal(new LegacyConfiguration(15,60,120,2,500),packet.Settings());
    }
    public static byte[] ConfigurationFrame(ushort firmware = 0x250, string? imei = null, ushort hardware = 0x125)
    {
        var offset = firmware >= 0x253 ? 22 : 4;
        var payload = new byte[4 + offset + 1 + 77];
        BinaryPrimitives.WriteUInt32BigEndian(payload, 123);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(4), hardware);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(6), firmware);
        if (imei != null) Convert.FromHexString(imei + "F").CopyTo(payload, 8);
        payload[4 + offset] = 6;
        payload[4 + offset + 1] = 20; // TimeWait: wait for a request/command answer, seconds.
        return LegacyPacket.Frame(1, 0x0d, payload);
    }
    [Theory]
    [InlineData(0x250, null, "2.80")]
    [InlineData(0x253, "123456789012345", "2.83")]
    public void PassportMatchesOriginalHardwareFirmwareAndBcdLayout(ushort firmware, string? imei, string version)
    {
        var packet = LegacyPacket.Decode(ConfigurationFrame(firmware, imei).AsSpan(3));
        Assert.Equal(new GpsDeviceDetails("Vitex", "ВРД Legacy 1.37", version, "123", imei)
        {
            PreviousDeviceName = "Vitex Legacy (HW 0x0125)"
        }, packet.DeviceDetails());
        Assert.Equal(TimeSpan.FromSeconds(20), packet.AnswerWaitTime());
    }
    [Theory]
    [InlineData(0x0200, "2.00")]
    [InlineData(0x0125, "1.37")]
    [InlineData(0x0210, "2.16")]
    [InlineData(0xFFFF, "255.255")]
    public void HardwareAndFirmwareUseDecimalByteVersions(ushort version, string expected)
    {
        var packet = LegacyPacket.Decode(ConfigurationFrame(hardware: version).AsSpan(3));
        Assert.Equal($"ВРД Legacy {expected}", packet.DeviceDetails().DeviceName);
    }
    [Fact]
    public void InvalidPackedImeiIsRejectedBeforeRegistration()
    {
        var frame = ConfigurationFrame(0x253, "123456789012345");
        var payload = frame.AsSpan(5, frame.Length - 7).ToArray();
        payload[8] = 0xA1;
        var invalid = LegacyPacket.Frame(1, 0x0d, payload);
        Assert.Throws<InvalidDataException>(() => LegacyPacket.Decode(invalid.AsSpan(3)));
    }
    private sealed class Store(bool fail=false,bool known=true) : IGpsStore
    {
        public List<GpsRecord> Records = new();
        public Task<GpsDevice?> Resolve(GpsIdentity id,CancellationToken ct)=>Task.FromResult<GpsDevice?>(known?new(id,12,34):null);
        public Task Save(GpsDevice d,GpsRecord[] records,CancellationToken ct)
        { if(fail) throw new InvalidOperationException("Simulated write failure");Assert.Equal("123",d.Identity.Value);Records.AddRange(records);return Task.CompletedTask; }
    }
    [Theory]
    [InlineData(false,true)]
    [InlineData(true,true)]
    [InlineData(false,false)]
    public async Task TcpFragmentationAckAndFailureCleanup(bool fail,bool known)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        var registry=new CollectorConnections();var store=new Store(fail,known);
        var server=Task.Run(async()=>{using var socket=await listener.AcceptTcpClientAsync(deadline.Token);try{await new LegacySession(store,registry).Run(socket.GetStream(),deadline.Token);}catch(Exception ex)when(ex is IOException or InvalidDataException or InvalidOperationException){} });
        using var client=new TcpClient();await client.ConnectAsync(IPAddress.Loopback,((IPEndPoint)listener.LocalEndpoint).Port,deadline.Token);
        await client.GetStream().WriteAsync(ConfigurationFrame(), deadline.Token);
        if (known)
            await client.GetStream().WriteAsync(LegacyPacket.Frame(7, 7, new byte[] { 26, 12, 9, 10, 20, 30 }), deadline.Token);
        var frame=Convert.FromHexString((string)Vectors.Last()[0]);
        if (known) foreach(var b in frame)await client.GetStream().WriteAsync(new byte[]{b},deadline.Token);
        if(fail || !known)
        {
            var reply=new byte[1];Assert.Equal(0,await client.GetStream().ReadAsync(reply,deadline.Token));Assert.Empty(store.Records);
        }
        else
        {
            var reply=new byte[12];await client.GetStream().ReadExactlyAsync(reply,deadline.Token);
            Assert.Equal(LegacyPacket.Frame(128,0,new byte[5]),reply);Assert.Single(store.Records);Assert.Equal(new[]{12},registry.Snapshot());
            client.Close();
        }
        await server.WaitAsync(deadline.Token);Assert.Empty(registry.Snapshot());
    }
    [ManagementDatabaseFact]
    public async Task SharedStorePersistsLegacyFieldsAndDeduplicatesInIsolatedDatabase()
    {
        var settings=new Npgsql.NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("TRACKNET_TEST_CONNECTION")){Pooling=false};
        var name="tracknet_legacy_test_"+Guid.NewGuid().ToString("N");
        await using var admin=new Npgsql.NpgsqlConnection(settings.ConnectionString);await admin.OpenAsync();
        await using(var create=new Npgsql.NpgsqlCommand("CREATE DATABASE "+name,admin))await create.ExecuteNonQueryAsync();
        try
        {
            settings.Database=name;
            await using var source=Npgsql.NpgsqlDataSource.Create(settings.ConnectionString);
            await using(var setup=source.CreateCommand("""
                CREATE TABLE module(id int primary key,serial_no text,imei text,accept_data bool,update_time timestamp);
                INSERT INTO module VALUES(12,'123',null,true,null);
                CREATE TABLE mobile(module_id int);
                CREATE TABLE vehicle(id int primary key,module_id int,latest_pos_time timestamp,latitude numeric,longitude numeric,speed int,direction int);
                INSERT INTO vehicle(id,module_id) VALUES(34,12);
                CREATE TABLE position(time timestamp,mobile_id int,state int,latitude numeric,longitude numeric,speed int,direction int,sattelits int,distance int,digital_im int,digital_is int,digital_os int,analog_is1 int,analog_is2 int,analog_is3 int);
                CREATE TABLE position_y2026m1() INHERITS(position);
                CREATE TABLE tracknet_gps_io(mobile_id int,time timestamp,source text,payload jsonb,PRIMARY KEY(mobile_id,time,source));
                """))await setup.ExecuteNonQueryAsync();
            var store=new PostgresGpsStore(source,TimeZoneInfo.Utc);
            var device=await store.Resolve(new(IdentityKind.SerialNumber,"123"),default);Assert.NotNull(device);
            var record=LegacyPacket.Decode(Convert.FromHexString((string)Vectors.Last()[0]).AsSpan(3)).Position();
            await store.Save(device,[record],default);await store.Save(device,[record],default);
            await using(var query=source.CreateCommand("SELECT state,distance,digital_im,digital_is,digital_os,analog_is1,analog_is2,analog_is3 FROM position"))
            { await using var r=await query.ExecuteReaderAsync();Assert.True(await r.ReadAsync());Assert.Equal(new[]{8192,123,7,3,2,11,22,33},Enumerable.Range(0,8).Select(r.GetInt32));Assert.False(await r.ReadAsync()); }
            await using(var query=source.CreateCommand("SELECT count(*) FROM tracknet_gps_io"))Assert.Equal(1L,await query.ExecuteScalarAsync());
            var changed=record with {Telemetry=record.Telemetry! with {Values=[new(0,"00")]}};
            await Assert.ThrowsAsync<InvalidDataException>(()=>store.Save(device,[changed],default));
        }
        finally {await using var drop=new Npgsql.NpgsqlCommand("DROP DATABASE "+name,admin);await drop.ExecuteNonQueryAsync();}
    }

}
