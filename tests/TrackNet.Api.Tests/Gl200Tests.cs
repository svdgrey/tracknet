using System.Text;
using TrackNet.Collectors.Gl200;
using TrackNet.Gps;
using Xunit;

namespace TrackNet.Api.Tests;

[Collection("Database")]
public sealed class Gl200Tests
{
    // Independent examples, supplied Queclink GL200 protocol V1.00 PDF pages 37, 51 and 62.
    public const string Position = "+RESP:GTFRI,020100,135790246811220,,0,0,1,1,4.3,92,70.0,121.354335,31.222073,20090214013254,0460,0000,18d8,6141,00,,20090214093254,11F0$";
    public const string Heartbeat = "+ACK:GTHBD,020100,135790246811220,,20100214093254,11F0$";
    public const string Version = "+RESP:GTVER,020100,135790246811220,,GL200,0100,0101,20100214093254,11F0$";
    [Fact]
    public void OfficialPositionHeartbeatAndPassport()
    {
        var packet = Gl200Packet.Parse(Position); var point = Assert.Single(packet.Positions);
        Assert.Equal(121.354335m, point.Longitude); Assert.Equal(31.222073m, point.Latitude);
        Assert.Equal(new DateTimeOffset(2009, 2, 14, 1, 32, 54, TimeSpan.Zero), point.Time);
        Assert.Equal(4, point.Speed); Assert.Equal(92, point.Direction); Assert.Equal("+SACK:11F0$", packet.Reply);
        Assert.Null(packet.Details.FirmwareVersion); Assert.Equal("Queclink", packet.Details.Manufacturer);
        Assert.Equal("+SACK:GTHBD,020100,11F0$", Gl200Packet.Parse(Heartbeat).Reply);
        var passport = Gl200Packet.Parse(Version);
        Assert.Equal("GL200 (HW 1.1)", passport.Details.DeviceName); Assert.Equal("1.0", passport.Details.FirmwareVersion);
    }
    [Fact]
    public void RepeatedPositionGroupsAreParsedIndependently()
    {
        var two = "+RESP:GTFRI,020100,135790246811220,,0,0,2,1,4.3,92,70.0,121.354335,31.222073,20090214013254,0460,0000,18d8,6141,00,0,4.3,92,70.0,121.354335,31.222073,20090101000000,0460,0000,18d8,6141,00,,20090214093254,11F0$";
        var records = Gl200Packet.Parse(two).Positions;
        Assert.Equal(2, records.Length); Assert.NotEqual(records[0].Time, records[1].Time);
        Assert.Equal(0, records[1].Satellites); Assert.Null(records[1].Speed);
    }
    [Theory]
    [InlineData("GTGEO")][InlineData("GTSPD")][InlineData("GTSOS")][InlineData("GTRTL")][InlineData("GTPNL")][InlineData("GTNMR")]
    public void SupportedReportsAndArchive(string type)
    {
        var packet = Gl200Packet.Parse(Position.Replace("GTFRI", type).Replace("+RESP", "+BUFF").Replace(",00,,", ",00,75,"));
        var p = Assert.Single(packet.Positions); Assert.Equal(75, p.LegacyInputs!.Analog1);
        Assert.NotEqual(0, p.LegacyInputs.State & 8);
        Assert.Equal(type == "GTSOS" ? 64 : 0, p.LegacyInputs.Inputs);
    }
    [Theory]
    [InlineData("count")][InlineData("imei")][InlineData("time")][InlineData("type")][InlineData("suffix")][InlineData("overflow")]
    public void RejectsMalformedBeforeAnySideEffects(string kind)
    {
        var message = kind switch
        {
            "count" => Position.Replace(",0,0,1,1,", ",0,0,2,1,"),
            "imei" => Position.Replace("135790246811220", "invalid"),
            "time" => Position.Replace("20090214013254", "20090230013254"),
            "type" => Position.Replace("GTFRI", "GTUNKNOWN"),
            "suffix" => Position[..^1],
            _ => Position + new string('A', Gl200Packet.MaxLength)
        };
        Assert.Throws<InvalidDataException>(() => Gl200Packet.Parse(message));
    }

    [Fact]
    public void UnreliableCoordinatesKeepPeripheralTelemetry()
    {
        var raw = Assert.Single(Gl200Packet.Parse(Position.Replace("121.354335", "181.0")).Positions);
        var saved = new GpsQualityPolicy().Evaluate(raw, DateTimeOffset.UtcNow);
        Assert.Contains("coordinate-range", saved.Quality!.Reasons);
        Assert.Equal(raw.Telemetry, saved.Telemetry);
        Assert.Equal(raw.LegacyInputs, saved.LegacyInputs);
        Assert.Equal(181m, saved.Quality.Longitude);
    }
    [Fact]
    public async Task FramingSupportsCoalescingAndRejectsTruncationAndUnboundedFrames()
    {
        var items = new List<string>();
        await foreach (var frame in Gl200Session.ReadFrames(new MemoryStream(Encoding.ASCII.GetBytes(Heartbeat + "\r\n" + Position)), default)) items.Add(frame);
        Assert.Equal(new[] { Heartbeat, Position }, items);
        await Assert.ThrowsAsync<EndOfStreamException>(async () => { await foreach (var _ in Gl200Session.ReadFrames(new MemoryStream("+RESP:"u8.ToArray()), default)) { } });
        await Assert.ThrowsAsync<InvalidDataException>(async () => { await foreach (var _ in Gl200Session.ReadFrames(new MemoryStream(Encoding.ASCII.GetBytes("+" + new string('A', Gl200Packet.MaxLength))), default)) { } });
    }

    private sealed class Store(bool reject = false, bool failSave = false) : IGpsStore
    {
        public int Saved;
        public Task<GpsDevice?> Resolve(GpsIdentity identity, CancellationToken ct) => Task.FromResult<GpsDevice?>(reject ? null : new(identity, 1, 2));
        public Task Save(GpsDevice device, GpsRecord[] records, CancellationToken ct)
        { if (failSave) throw new InvalidOperationException("Simulated write failure"); Saved += records.Length; return Task.CompletedTask; }
    }
    [Theory]
    [InlineData(false, false)][InlineData(true, false)][InlineData(false, true)]
    public async Task TcpAcknowledgesOnlyAfterSuccessfulProcessing(bool reject, bool failSave)
    {
        var store = new Store(reject, failSave); var presence = new CollectorConnections();
        var run = OtherCollectorRegistrationTests.Exchange(new Gl200Session(store, presence).Run, async (stream, ct) =>
        {
            foreach (var b in Encoding.ASCII.GetBytes(Position)) await stream.WriteAsync(new byte[] { b }, ct);
            if (reject || failSave) { Assert.Equal(0, await stream.ReadAsync(new byte[1], ct)); return; }
            var ack = new byte[11]; await stream.ReadExactlyAsync(ack, ct);
            Assert.Equal("+SACK:11F0$", Encoding.ASCII.GetString(ack)); Assert.Equal(1, store.Saved);
        });
        if (reject) await Assert.ThrowsAsync<InvalidDataException>(() => run);
        else if (failSave) await Assert.ThrowsAsync<InvalidOperationException>(() => run);
        else await run;
        Assert.Empty(presence.Snapshot());
    }

    [ManagementDatabaseFact]
    public Task RegistersUpdatesPassportAndPersistsGpsWithDeduplication() => OtherCollectorRegistrationTests.Database(async source =>
    {
        var store = new PostgresGpsStore(source, TimeZoneInfo.Utc, qualityOptions: new() { UkraineOnly = false });
        var session = new Gl200Session(store, new CollectorConnections());
        async Task Send(string message, string expected) => await OtherCollectorRegistrationTests.Exchange(session.Run, async (stream, ct) =>
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes(message), ct);
            var answer = new byte[expected.Length]; await stream.ReadExactlyAsync(answer, ct); Assert.Equal(expected, Encoding.ASCII.GetString(answer));
        });
        await Send(Heartbeat, "+SACK:GTHBD,020100,11F0$");
        await Send(Version, "+SACK:11F0$");
        await Send(Position, "+SACK:11F0$"); // Detached: no position/IO tables needed.
        await using (var passport = source.CreateCommand("SELECT manufacturer || ':' || device_name || ':' || version FROM module"))
            Assert.Equal("Queclink:GL200 (HW 1.1):1.0", await passport.ExecuteScalarAsync());
        await using (var setup = source.CreateCommand("""
            ALTER TABLE module ADD COLUMN update_time timestamp;
            ALTER TABLE vehicle ADD COLUMN latest_pos_time timestamp, ADD COLUMN latitude numeric, ADD COLUMN longitude numeric, ADD COLUMN speed int, ADD COLUMN direction int;
            INSERT INTO vehicle(id,module_id) SELECT 34,id FROM module;
            CREATE TABLE position(time timestamp,mobile_id int,state int,latitude numeric,longitude numeric,speed int,direction int,sattelits int,distance int,digital_im int,digital_is int,digital_os int,analog_is1 int,analog_is2 int,analog_is3 int);
            CREATE TABLE position_y2009m2() INHERITS(position);
            CREATE TABLE tracknet_gps_io(mobile_id int,time timestamp,source text,payload jsonb,PRIMARY KEY(mobile_id,time,source));
            """)) await setup.ExecuteNonQueryAsync();
        await Send(Position, "+SACK:11F0$");
        await Send(Position.Replace("+RESP", "+BUFF").Replace("11F0$", "11F1$"), "+SACK:11F1$");
        await using (var count = source.CreateCommand("SELECT count(*) FROM position")) Assert.Equal(1L, await count.ExecuteScalarAsync());
        await using (var count = source.CreateCommand("SELECT count(*) FROM tracknet_gps_io WHERE source='gl200'")) Assert.Equal(1L, await count.ExecuteScalarAsync());
        await using (var disable = source.CreateCommand("UPDATE module SET accept_data=false")) await disable.ExecuteNonQueryAsync();
        await Assert.ThrowsAsync<InvalidDataException>(() => OtherCollectorRegistrationTests.Exchange(session.Run, async (stream, ct) =>
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes(Heartbeat), ct); Assert.Equal(0, await stream.ReadAsync(new byte[1], ct));
        }));
        await using (var count = source.CreateCommand("SELECT count(*) FROM module")) Assert.Equal(1L, await count.ExecuteScalarAsync());
    });
}
