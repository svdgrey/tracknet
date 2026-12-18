using TrackNet.Collectors.ITrackA1;
using TrackNet.Gps;
using Xunit;
using static System.Buffers.Binary.BinaryPrimitives;

namespace TrackNet.Api.Tests;

[Collection("Database")]
public sealed class ITrackA1Tests
{
    internal static byte[] Frame(uint meters = 100, byte second = 1, bool heartbeat = false)
    {
        var b = new byte[heartbeat ? 22 : 62];
        b[0] = 0xfa;
        b[1] = second;
        b[3] = 2;
        WriteUInt64BigEndian(b.AsSpan(4), 352123456789012);
        b[13] = heartbeat ? (byte)0xab : (byte)1;
        b[15] = (byte)(b.Length - 16);
        new byte[] { 12, 3, second, 24, 2, 29 }.CopyTo(b, 16);
        if (heartbeat) return b;
        WriteInt32BigEndian(b.AsSpan(22), 5045012);
        WriteInt32BigEndian(b.AsSpan(26), -3052001);
        b[30] = b[31] = 255;
        b[32] = 254;
        WriteUInt16BigEndian(b.AsSpan(33), 150);
        WriteUInt16BigEndian(b.AsSpan(35), 2705);
        WriteUInt32BigEndian(b.AsSpan(37), meters);
        b[42] = 9;
        b[45] = 2;
        return b;
    }

    [Fact]
    public void Signed_fields_and_units()
    {
        var packet = ITrackA1Packet.Parse(Frame());
        Assert.Equal("352123456789012", packet.ModemId);
        var point = packet.Position!;
        Assert.Equal(new DateTimeOffset(2024, 2, 29, 12, 3, 1, TimeSpan.Zero), point.Time);
        Assert.Equal(50.45012m, point.Latitude);
        Assert.Equal(-30.52001m, point.Longitude);
        Assert.Equal(-2, point.Telemetry!.Altitude);
        Assert.Equal(54, point.Speed);
        Assert.Equal(270, point.Direction);
        Assert.Equal(8192, point.LegacyInputs!.State);
        Assert.Equal("FA0100030000", Convert.ToHexString(packet.Ack()));
        PostgresGpsStore.Validate(point);
    }

    [Theory]
    [InlineData(2, 2)]
    [InlineData(3, 3)]
    [InlineData(13, 171)]
    [InlineData(14, 255)]
    [InlineData(15, 45)]
    [InlineData(20, 13)]
    public void Rejects_invalid_packets(int index, byte value)
    {
        var frame = Frame();
        frame[index] = value;
        Assert.Throws<InvalidDataException>(() => ITrackA1Packet.Parse(frame));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1024)]
    public async Task Heartbeat_and_odometer_across_reads(int chunk)
    {
        var store = new Store();
        var presence = new CollectorConnections();
        using var wire = new Wire([..Frame(heartbeat:true), ..Frame(), ..Frame(125,2), ..Frame(4,3)], chunk);
        await new ITrackA1Session(store, presence).Run(wire, default);
        Assert.Equal(new int?[] { 0, 25, 0 }, store.Points.Select(p => p.DistanceMeters));
        Assert.Equal("FA0100030000FA0100030000FA0200030000FA0300030000", Convert.ToHexString(wire.ToArray()));
        Assert.Empty(presence.Snapshot());
    }

    [Fact]
    public async Task Failed_save_does_not_acknowledge()
    {
        using var wire = new Wire(Frame());
        await Assert.ThrowsAsync<IOException>(() => new ITrackA1Session(new Store(true), new()).Run(wire, default));
        Assert.Empty(wire.ToArray());
    }

    [Fact]
    public async Task Refuses_modem_switch()
    {
        var other = Frame();
        other[11]++;
        using var wire = new Wire([..Frame(), ..other]);
        await Assert.ThrowsAsync<InvalidDataException>(() => new ITrackA1Session(new Store(), new()).Run(wire, default));
        Assert.Equal(6, wire.Length);
    }

    [Fact]
    public async Task No_ack_for_truncated_frame()
    {
        using var wire = new Wire(Frame()[..61]);
        await Assert.ThrowsAsync<EndOfStreamException>(() => new ITrackA1Session(new Store(), new()).Run(wire, default));
        Assert.Empty(wire.ToArray());
    }

    [ManagementDatabaseFact]
    public Task Stores_kyiv_positions_and_acks_retry_over_tcp() => OtherCollectorRegistrationTests.Database(async source =>
    {
        await using var create = source.CreateCommand("""
            ALTER TABLE module ADD COLUMN update_time timestamp;
            ALTER TABLE vehicle ADD COLUMN latest_pos_time timestamp, ADD COLUMN latitude numeric,
                ADD COLUMN longitude numeric, ADD COLUMN speed int, ADD COLUMN direction int;
            INSERT INTO module(imei,state) VALUES ('352123456789012',false);
            INSERT INTO vehicle(id,module_id) SELECT 34,id FROM module;
            CREATE TABLE position(time timestamp,mobile_id int,state int,latitude numeric,longitude numeric,speed int,
                direction int,sattelits int,distance int,digital_im int,digital_is int,digital_os int,
                analog_is1 int,analog_is2 int,analog_is3 int);
            CREATE TABLE position_y2024m2() INHERITS(position);
            CREATE TABLE tracknet_gps_io(mobile_id int,time timestamp,source text,payload jsonb,PRIMARY KEY(mobile_id,time,source));
            """);
        await create.ExecuteNonQueryAsync();
        var session = new ITrackA1Session(new PostgresGpsStore(source, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv"), false, qualityOptions: new() { UkraineOnly = false }), new());
        await OtherCollectorRegistrationTests.Exchange(session.Run, async (stream, ct) =>
        {
            var retry = Frame(125, 2);
            retry[56] = 13;
            foreach (var b in new[] { Frame(heartbeat:true), Frame(), Frame(125,2), retry })
            {
                await stream.WriteAsync(b, ct);
                var ack = new byte[6];
                await stream.ReadExactlyAsync(ack, ct);
                Assert.Equal(new byte[] { 250, b[1], 0, 3, 0, 0 }, ack);
            }
        });
        using var reconnect = new Wire(Frame(125, 2));
        await session.Run(reconnect, default);
        Assert.Equal(6, reconnect.Length);
        using var conflict = new Wire(Frame(126, 2));
        await Assert.ThrowsAsync<InvalidDataException>(() => session.Run(conflict, default));
        Assert.Empty(conflict.ToArray());
        await using var check = source.CreateCommand("""
            SELECT count(*)=2 AND sum(distance)=25 AND min(time)=timestamp '2024-02-29 14:03:01'
              AND (SELECT count(*) FROM tracknet_gps_io WHERE source='itrack-a1')=2
            FROM position WHERE mobile_id=34
            """);
        Assert.Equal(true, await check.ExecuteScalarAsync());
    });

    private sealed class Wire(byte[] input, int chunk = 1024) : MemoryStream
    {
        private int offset;
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            int n = Math.Min(input.Length - offset, Math.Min(chunk, buffer.Length));
            input.AsMemory(offset, n).CopyTo(buffer);
            offset += n;
            return ValueTask.FromResult(n);
        }
    }

    private sealed class Store(bool fail = false) : IGpsStore
    {
        public List<GpsRecord> Points { get; } = [];
        public Task<GpsDevice?> Resolve(GpsIdentity identity, CancellationToken ct) =>
            Task.FromResult<GpsDevice?>(new(identity, 1, 2));
        public Task Save(GpsDevice device, GpsRecord[] records, CancellationToken ct)
        {
            if (fail) throw new IOException();
            Points.AddRange(records);
            return Task.CompletedTask;
        }
    }
}
