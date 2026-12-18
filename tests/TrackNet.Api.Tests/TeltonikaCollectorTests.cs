using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TrackNet.Collectors.Teltonika;
using TrackNet.Data;
using TrackNet.Data.Entities;
using TrackNet.Gps;
using Xunit;

namespace TrackNet.Api.Tests;

[Collection("Database")]
public sealed class TeltonikaCollectorTests
{
    // Independent golden vector: https://wiki.teltonika-gps.com/view/Codec (Codec 8, first example).
    private static readonly byte[] Example = Convert.FromHexString("000000000000003608010000016B40D8EA30010000000000000000000000000000000105021503010101425E0F01F10000601A014E0000000000000000010000C7CF");
    private static readonly DateTimeOffset Start = new(2001, 12, 15, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void DecodesOfficialExtendedVectorWithoutLosingIoWidths()
    {
        var frame = Convert.FromHexString("000000000000004A8E010000016B412CEE000100000000000000000000000000000000010005000100010100010011001D00010010015E2C880002000B000000003544C87A000E000000001DD7E06A00000100002994");
        var record = Assert.Single(Decode(frame));
        Assert.Equal(1560166592000, record.Time.ToUnixTimeMilliseconds());
        var io = record.Telemetry!;
        Assert.Equal(1, io.EventId); Assert.Equal(5, io.Values.Count);
        Assert.Contains(new GpsIoValue(1, "01"), io.Values);
        Assert.Contains(new GpsIoValue(17, "001D"), io.Values);
        Assert.Contains(new GpsIoValue(16, "015E2C88"), io.Values);
        Assert.Contains(new GpsIoValue(11, "000000003544C87A"), io.Values);
    }

    [Fact]
    public void ExtendedPreservesHighIdsVariableBytesAndUnsigned64BitValues()
    {
        var telemetry = Assert.Single(Decode(ExtendedFrame(Start))).Telemetry!;
        Assert.Equal(500, telemetry.EventId);
        Assert.Contains(new GpsIoValue(500, "AB00FF"), telemetry.Values);
        Assert.Contains(new GpsIoValue(78, "FFFFFFFFFFFFFFFF"), telemetry.Values);
        Assert.Contains(new GpsIoValue(66, "2EE0"), telemetry.Values);
        Assert.Equal(5, telemetry.Values.Count);
    }

    [Theory]
    [InlineData("duplicate")]
    [InlineData("length")]
    [InlineData("total")]
    [InlineData("count")]
    [InlineData("crc")]
    [InlineData("trailing")]
    public void ExtendedRejectsMalformedIo(string kind)
    {
        var data = ExtendedFrame(Start, duplicate: kind == "duplicate", claimedLength: kind == "length" ? 65535 : 3)[8..^4];
        if (kind == "total") data[29]++;
        if (kind == "count") data[^1]++;
        if (kind == "trailing") data = [..data, 0];
        uint crc = Codec8.Crc(data);
        if (kind == "crc") crc ^= 1;
        Assert.Throws<InvalidDataException>(() => Codec8.Decode(data, crc));
    }

    [Fact]
    public void ExtendedRejectsEveryTruncatedPrefix()
    {
        var data = ExtendedFrame(Start)[8..^4];
        for (var n = 0; n < data.Length; n++)
        {
            var prefix = data[..n];
            Assert.Throws<InvalidDataException>(() => Codec8.Decode(prefix, Codec8.Crc(prefix)));
        }
    }

    [Theory]
    [InlineData("odd")]
    [InlineData("hex")]
    [InlineData("duplicate")]
    [InlineData("source")]
    [InlineData("oversize")]
    public void CommonStoreValidatesTelemetryBeforeOpeningDatabase(string kind)
    {
        var record = Assert.Single(Decode(ExtendedFrame(Start)));
        var telemetry = record.Telemetry!;
        telemetry = kind switch
        {
            "odd" => telemetry with { Values = [new(1, "F")] },
            "hex" => telemetry with { Values = [new(1, "XX")] },
            "duplicate" => telemetry with { Values = [new(1, "01"), new(1, "00")] },
            "source" => telemetry with { Source = "invalid source" },
            _ => telemetry with { Values = [new(1, new string('F', 131074))] }
        };
        Assert.Throws<InvalidDataException>(() => PostgresGpsStore.Validate(record with { Telemetry = telemetry }));
    }

    [Fact]
    public void DecodesOfficialVectorAndSignedCoordinates()
    {
        var record = Assert.Single(Decode(Example));
        Assert.Equal(1560161086000, record.Time.ToUnixTimeMilliseconds());
        Assert.Equal(0, record.Satellites);
        var signed = Assert.Single(Decode(Frame(Start)));
        Assert.Equal(-30m, signed.Longitude);
        Assert.Equal(50m, signed.Latitude);
        Assert.Equal(20, signed.Speed);
    }

    [Theory]
    [InlineData("crc")]
    [InlineData("codec")]
    [InlineData("count")]
    [InlineData("io")]
    [InlineData("truncated")]
    [InlineData("trailing")]
    public void RejectsMalformedPayload(string kind)
    {
        var data = Example[8..^4];
        switch (kind)
        {
            case "codec": data[0] = 0x10; break;
            case "count": data[^1] = 2; break;
            case "io": data[27]++; break;
            case "truncated": data = data[..^2]; break;
            case "trailing": data = [..data, 0]; break;
        }
        uint crc = Codec8.Crc(data);
        if (kind == "crc") crc ^= 1;
        Assert.Throws<InvalidDataException>(() => Codec8.Decode(data, crc));
    }

    [Fact]
    public void ExcessDirectionWrapsAndKeepsNavigationAndIo()
    {
        var data = Frame(Start)[8..^4]; data[21] = 0xff;
        var raw = Assert.Single(Codec8.Decode(data, Codec8.Crc(data)));
        var saved = new GpsQualityPolicy(new() { UkraineOnly = false }).Evaluate(raw, DateTimeOffset.UtcNow);
        Assert.True(raw.Direction > 360);
        Assert.Equal(raw with { Direction = (raw.Direction - 1) % 360 + 1 }, saved);
    }

    [Fact]
    public async Task FragmentedTcpAcknowledgesOnlyAfterSaveCompletes()
    {
        var store = new TestStore();
        await using var peer = await Peer.Open(store);
        await Handshake(peer.Stream, "356307042441013", peer.Token);
        var frame = ExtendedFrame(Start);
        foreach (var value in frame) await peer.Stream.WriteAsync(new byte[] { value }, peer.Token);
        var reply = new byte[4];
        var pending = peer.Stream.ReadExactlyAsync(reply, peer.Token).AsTask();
        await store.Entered.Task.WaitAsync(peer.Token);
        Assert.False(pending.IsCompleted);
        Assert.Equal(IdentityKind.Imei, store.Identity!.Kind);
        Assert.Equal("356307042441013", store.Identity.Value);
        Assert.Equal(Start, Assert.Single(store.Records!).Time);
        store.Committed.SetResult();
        await pending;
        Assert.Equal(1, BinaryPrimitives.ReadInt32BigEndian(reply));
        // Two frames in a single TCP write must yield two distinct acknowledgements.
        await peer.Stream.WriteAsync(frame.Concat(frame).ToArray(), peer.Token);
        var both = new byte[8]; await peer.Stream.ReadExactlyAsync(both, peer.Token);
        Assert.Equal(Convert.FromHexString("0000000100000001"), both);
    }

    [Fact]
    public async Task StorageFailureClosesWithoutSuccessfulAcknowledgement()
    {
        var store = new TestStore { FailSave = true };
        await using var peer = await Peer.Open(store);
        await Handshake(peer.Stream, "356307042441013", peer.Token);
        await peer.Stream.WriteAsync(Frame(Start), peer.Token);
        Assert.Equal(0, await peer.Stream.ReadAsync(new byte[4], peer.Token));
        Assert.IsType<InvalidDataException>(await peer.Finished);
    }

    [Theory]
    [InlineData("356307042441013", true)]
    [InlineData("35630704244101X", false)]
    [InlineData("123", false)]
    public async Task RejectsUnknownOrMalformedImei(string imei, bool shouldResolve)
    {
        var store = new TestStore { Unknown = true };
        await using var peer = await Peer.Open(store);
        await Handshake(peer.Stream, imei, peer.Token, expected: 0);
        Assert.Equal(shouldResolve, store.Identity != null);
        Assert.Null(store.Records);
    }

    [ManagementDatabaseFact]
    public async Task TcpBatchPersistsAndDeduplicatesUsingSharedStore()
    {
        await using var db = new TrackNetDbContext(new DbContextOptionsBuilder<TrackNetDbContext>().UseNpgsql(Environment.GetEnvironmentVariable("TRACKNET_TEST_CONNECTION")).Options);
        await using var source = NpgsqlDataSource.Create(Environment.GetEnvironmentVariable("TRACKNET_TEST_CONNECTION")!);
        var module = new Module { Imei = "999" + Random.Shared.NextInt64(100000000000, 999999999999) };
        db.Add(module); await db.SaveChangesAsync();
        var vehicle = new Vehicle { Name = "teltonika-test-" + module.Imei, ImageId = 1, ModuleId = module.Id };
        db.Add(vehicle); await db.SaveChangesAsync();
        try
        {
            await using var peer = await Peer.Open(new PostgresGpsStore(source, TimeZoneInfo.Utc, qualityOptions: new() { UkraineOnly = false }), external: true);
            await Handshake(peer.Stream, module.Imei!, peer.Token);
            foreach (var time in new[] { Start, Start, Start.AddMinutes(2), Start.AddMinutes(1) })
            {
                await peer.Stream.WriteAsync(time == Start ? Frame(time) : ExtendedFrame(time), peer.Token);
                var reply = new byte[4]; await peer.Stream.ReadExactlyAsync(reply, peer.Token);
                Assert.Equal(1, BinaryPrimitives.ReadInt32BigEndian(reply));
            }
            Assert.Equal(3, await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM public.position WHERE mobile_id={vehicle.Id} AND time >= '2001-12-15' AND time < '2001-12-16'").SingleAsync());
            Assert.Equal(Start.AddMinutes(2).DateTime, await db.Vehicles.Where(v => v.Id == vehicle.Id).Select(v => v.LatestPosTime).SingleAsync());
            Assert.Equal(3, await IoCount(db, vehicle.Id));
            var json = await db.Database.SqlQuery<string>($"SELECT payload::text AS \"Value\" FROM public.tracknet_gps_io WHERE mobile_id={vehicle.Id} AND time=TIMESTAMP '2001-12-15 00:02:00'").SingleAsync();
            using (var document = System.Text.Json.JsonDocument.Parse(json))
            {
                Assert.Equal(500, document.RootElement.GetProperty("EventId").GetInt32());
                Assert.Contains(document.RootElement.GetProperty("Values").EnumerateArray(), v => v.GetProperty("Id").GetInt32() == 500 && v.GetProperty("Hex").GetString() == "AB00FF");
            }
            // IO is preserved without GPS fix, too.
            var noFix = ExtendedFrame(Start.AddMinutes(3));
            noFix[8 + 23] = 0;
            BinaryPrimitives.WriteInt32BigEndian(noFix.AsSpan(8 + 15), 510000000);
            SetCrc(noFix);
            await peer.Stream.WriteAsync(noFix, peer.Token);
            var noFixAck = new byte[4]; await peer.Stream.ReadExactlyAsync(noFixAck, peer.Token);
            Assert.Equal(1, BinaryPrimitives.ReadInt32BigEndian(noFixAck));
            // The map retains the last valid fix even when a new packet reports different coordinates.
            var latest = await db.Vehicles.Where(v => v.Id == vehicle.Id).Select(v => new { v.Latitude, v.Speed, v.LatestPosTime }).SingleAsync();
            Assert.Equal(50m, latest.Latitude);
            Assert.Null(latest.Speed);
            Assert.Equal(Start.AddMinutes(2).DateTime, latest.LatestPosTime);
            Assert.Equal(4, await IoCount(db, vehicle.Id));
            var store = new PostgresGpsStore(source, TimeZoneInfo.Utc, qualityOptions: new() { UkraineOnly = false });
            var device = (await store.Resolve(new(IdentityKind.Imei, module.Imei!), default))!;
            var repeated = Assert.Single(Decode(ExtendedFrame(Start.AddMinutes(2))));
            // Same values in different order/case are an identical repeat.
            await store.Save(device, [repeated with { Telemetry = repeated.Telemetry! with { Values = repeated.Telemetry!.Values.Reverse().Select(v => v with { Hex = v.Hex.ToLowerInvariant() }).ToArray() } }], default);
            Assert.Equal(4, await IoCount(db, vehicle.Id));
            var conflict = Assert.Single(Decode(ExtendedFrame(Start.AddMinutes(2), variable: 0xcd)));
            var earlier = Assert.Single(Decode(ExtendedFrame(Start.AddSeconds(-1))));
            await Assert.ThrowsAsync<InvalidDataException>(() => store.Save(device, [earlier, conflict], default));
            Assert.Equal(4, await IoCount(db, vehicle.Id));
            Assert.Equal(0, await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM public.position WHERE mobile_id={vehicle.Id} AND time=TIMESTAMP '2001-12-14 23:59:59'").SingleAsync());
            await db.Vehicles.Where(v => v.Id == vehicle.Id).ExecuteUpdateAsync(s => s.SetProperty(v => v.ModuleId, (int?)null));
            await peer.Stream.WriteAsync(ExtendedFrame(Start.AddMinutes(4)), peer.Token);
            Assert.Equal(0, await peer.Stream.ReadAsync(new byte[4], peer.Token));
        }
        finally
        {
            await db.Database.ExecuteSqlAsync($"DELETE FROM public.tracknet_gps_io WHERE mobile_id={vehicle.Id}");
            await db.Database.ExecuteSqlAsync($"DELETE FROM public.position WHERE mobile_id={vehicle.Id} AND time >= '2001-12-14' AND time < '2001-12-16'");
            await db.Vehicles.Where(v => v.Id == vehicle.Id).ExecuteDeleteAsync();
            await db.Modules.Where(m => m.Id == module.Id).ExecuteDeleteAsync();
        }
    }

    private static Task<int> IoCount(TrackNetDbContext db, int vehicleId) => db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM public.tracknet_gps_io WHERE mobile_id={vehicleId}").SingleAsync();

    private static byte[] ExtendedFrame(DateTimeOffset time, byte variable = 0xab, bool duplicate = false, int claimedLength = 3)
    {
        using var body = new MemoryStream();
        body.Write(Frame(time).AsSpan(8, 26));
        body.Position = 0; body.WriteByte(0x8e); body.Position = body.Length;
        void Word(int value) { var bytes = new byte[2]; BinaryPrimitives.WriteUInt16BigEndian(bytes, (ushort)value); body.Write(bytes); }
        Word(500); Word(5);
        Word(1); Word(239); body.WriteByte(1);
        Word(1); Word(66); Word(12000);
        Word(1); Word(16); body.Write(Convert.FromHexString("00000100"));
        Word(1); Word(78); body.Write(Convert.FromHexString("FFFFFFFFFFFFFFFF"));
        Word(1); Word(duplicate ? 239 : 500); Word(claimedLength); body.Write([variable, 0, 255]);
        body.WriteByte(1);
        var payload = body.ToArray(); var frame = new byte[payload.Length + 12];
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(4), payload.Length); payload.CopyTo(frame, 8);
        SetCrc(frame); return frame;
    }
    private static void SetCrc(byte[] frame) => BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(frame.Length - 4), Codec8.Crc(frame.AsSpan(8, frame.Length - 12)));

    private static GpsRecord[] Decode(byte[] frame) => Codec8.Decode(frame.AsSpan(8, frame.Length - 12), BinaryPrimitives.ReadUInt32BigEndian(frame.AsSpan(frame.Length - 4)));
    private static byte[] Frame(DateTimeOffset time)
    {
        var frame = Example.ToArray();
        var payload = frame.AsSpan(8, frame.Length - 12);
        BinaryPrimitives.WriteInt64BigEndian(payload[2..], time.ToUnixTimeMilliseconds());
        BinaryPrimitives.WriteInt32BigEndian(payload[11..], -300000000);
        BinaryPrimitives.WriteInt32BigEndian(payload[15..], 500000000);
        payload[23] = 8;
        BinaryPrimitives.WriteUInt16BigEndian(payload[24..], 20);
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(frame.Length - 4), Codec8.Crc(payload));
        return frame;
    }
    private static async Task Handshake(Stream stream, string imei, CancellationToken ct, byte expected = 1)
    {
        var data = Encoding.ASCII.GetBytes(imei); var length = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(length, (ushort)data.Length);
        await stream.WriteAsync(length, ct); await stream.WriteAsync(data, ct);
        var ack = new byte[1]; await stream.ReadExactlyAsync(ack, ct); Assert.Equal(expected, ack[0]);
    }
    private sealed class TestStore : IGpsStore
    {
        public bool Unknown, FailSave;
        public GpsIdentity? Identity;
        public GpsRecord[]? Records;
        public TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Committed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<GpsDevice?> Resolve(GpsIdentity identity, CancellationToken ct)
        { Identity = identity; return Task.FromResult(Unknown ? null : new GpsDevice(identity, 1, 1)); }
        public async Task Save(GpsDevice device, GpsRecord[] records, CancellationToken ct)
        {
            Records = records; Entered.TrySetResult();
            if (FailSave) throw new InvalidDataException("Simulated storage failure.");
            await Committed.Task.WaitAsync(ct);
        }
    }
    private sealed class Peer : IAsyncDisposable
    {
        private readonly CancellationTokenSource stopping = new(TimeSpan.FromSeconds(15));
        private readonly TcpClient client = new();
        private TcpListener? listener;
        public Task<Exception?> Finished = Task.FromResult<Exception?>(null);
        public NetworkStream Stream => client.GetStream();
        public CancellationToken Token => stopping.Token;
        public static async Task<Peer> Open(IGpsStore store, bool external = false)
        {
            var peer = new Peer();
            if (!external || !int.TryParse(Environment.GetEnvironmentVariable("TRACKNET_TEST_TELTONIKA_PORT"), out var port))
            {
                peer.listener = new(IPAddress.Loopback, 0); peer.listener.Start();
                port = ((IPEndPoint)peer.listener.LocalEndpoint).Port;
                peer.Finished = Task.Run(async () =>
                {
                    try
                    {
                        using var socket = await peer.listener.AcceptTcpClientAsync(peer.Token);
                        await new TeltonikaSession(store).Run(socket.GetStream(), peer.Token);
                        return (Exception?)null;
                    }
                    catch (Exception ex) { return ex; }
                });
            }
            await peer.client.ConnectAsync(IPAddress.Loopback, port, peer.Token); return peer;
        }
        public async ValueTask DisposeAsync()
        {
            client.Dispose(); stopping.Cancel(); listener?.Stop(); await Finished; stopping.Dispose();
        }
    }
}
