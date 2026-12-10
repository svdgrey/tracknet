using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using TrackNet.Api.Modules;
using TrackNet.Collectors.Automate;
using TrackNet.Collectors.Teltonika;
using TrackNet.Collectors.VitexLegacy;
using TrackNet.Collectors.VitexProto2;
using TrackNet.Gps;
using TrackNet.Gps.Tracing;
using Vitex.Automate;
using Vitex.Protocol;
using Xunit;

namespace TrackNet.Api.Tests;

public sealed class DeviceTraceTests
{
    [Theory]
    [InlineData(TraceWireFormat.Legacy)]
    [InlineData(TraceWireFormat.Proto2)]
    [InlineData(TraceWireFormat.Automate)]
    [InlineData(TraceWireFormat.AutomateSpecification)]
    public void FrameBoundariesDoNotDependOnTcpChunks(TraceWireFormat format)
    {
        var wire = format switch
        {
            TraceWireFormat.Proto2 => new PacketCodec().Encode(new Packet(5, PacketFlags.None, [Blocks.Time(DateTimeOffset.UtcNow)])),
            TraceWireFormat.AutomateSpecification => AutomateCodec.Encode(new(5, AutomatePacketType.Sync, [26, 12, 9, 1, 2, 3]), AutomateWireProfile.Specification),
            _ => LegacyPacket.Frame(5, 2, [26, 12, 9, 1, 2, 3])
        };
        for (var split = 0; split <= wire.Length; split++)
        {
            var frames = new List<byte[]>();
            var framer = new TraceFramer(format, true, (bytes, error) => { Assert.Null(error); frames.Add(bytes); });
            framer.Add(wire.AsSpan(0, split));
            framer.Add(wire.AsSpan(split).ToArray().Concat(wire).ToArray());
            framer.Finish();
            Assert.Equal(2, frames.Count); Assert.All(frames, bytes => Assert.Equal(wire, bytes));
        }
    }

    [Fact]
    public void NoiseBadCrcAndIncompleteFrameAreVisibleAndResynchronize()
    {
        var valid = LegacyPacket.Frame(1, 2, [26, 12, 9, 0, 0, 0]);
        var invalid = (byte[])valid.Clone(); invalid[^1] ^= 1;
        var results = new List<(byte[] bytes, string? error)>();
        var framer = new TraceFramer(TraceWireFormat.Legacy, true, (b, e) => results.Add((b, e)));
        framer.Add(new byte[] { 1, 2, 3 }.Concat(invalid).Concat(valid).Concat(valid[..5]).ToArray()); framer.Finish();
        Assert.Contains(results, item => item.error?.Contains("CRC") == true);
        Assert.Contains(results, item => item.error == null && item.bytes.SequenceEqual(valid));
        Assert.Contains(results, item => item.error?.Contains("Incomplete") == true);
    }

    [Fact]
    public void TeltonikaAcknowledgementsAndGl200LinesArePackets()
    {
        var results = new List<byte[]>();
        var teltonika = new TraceFramer(TraceWireFormat.Teltonika, false, (b, e) => { Assert.Null(e); results.Add(b); });
        teltonika.Add([1, 0]); teltonika.Add([0, 0, 2]);
        Assert.Equal(new byte[] { 1 }, results[0]); Assert.Equal(new byte[] { 0, 0, 0, 2 }, results[1]);
        results.Clear();
        var gl200 = new TraceFramer(TraceWireFormat.Gl200, true, (b, e) => { Assert.Null(e); results.Add(b); });
        gl200.Add(Encoding.ASCII.GetBytes("+ACK:GTH")); gl200.Add(Encoding.ASCII.GetBytes("BD,1$\r\n+ACK:GTHBD,2$"));
        Assert.Equal(2, results.Count);
    }

    [Fact]
    public async Task IdentityBeforeSubscriptionIsRetainedButOldPacketsAreNotReplayed()
    {
        var hub = new DeviceTraceHub("test", TraceWireFormat.Legacy, (_, _) => new("SYNC", null));
        using var other = hub.Subscribe(43);
        await hub.Run(new MemoryStream(), async (stream, ct) =>
        {
            DeviceTraceContext.Identify(42);
            await stream.WriteAsync(LegacyPacket.Frame(1, 2, [26, 12, 9, 0, 0, 0]), ct);
            using var subscription = hub.Subscribe(42);
            Assert.False(subscription.Reader.TryRead(out _));
            var wire = LegacyPacket.Frame(2, 2, [26, 12, 9, 0, 0, 1]);
            await stream.WriteAsync(wire, ct);
            var packet = await subscription.Reader.ReadAsync(ct);
            Assert.Equal("tx", packet.Direction); Assert.Equal(Convert.ToHexString(wire), packet.Packet.GetProperty("rawHex").GetString());
            Assert.False(other.Reader.TryRead(out _));
        }, default);
        using var later = hub.Subscribe(42); Assert.False(later.Reader.TryRead(out _));
    }

    [Fact]
    public async Task TraceSerializationFailureCannotBreakTheDeviceSession()
    {
        var hub = new DeviceTraceHub("test", TraceWireFormat.Legacy, (_, _) => new("Unserializable", new { value = double.NaN }));
        using var subscription = hub.Subscribe(42);
        await hub.Run(new MemoryStream(), async (stream, ct) =>
        {
            DeviceTraceContext.Identify(42);
            var wire = LegacyPacket.Frame(2, 2, [26, 12, 9, 0, 0, 1]);
            await stream.WriteAsync(wire, ct);
        }, default);
        var packets = Drain(subscription);
        var tx = Assert.Single(packets, p => p.Direction == "tx");
        Assert.Contains("Cannot represent", tx.Packet.GetProperty("error").GetString());
        Assert.NotEmpty(tx.Packet.GetProperty("rawHex").GetString()!);
    }

    [Fact]
    public async Task SlowSubscriberClosesExplicitlyWithoutBlockingIngestion()
    {
        var hub = new DeviceTraceHub("test", TraceWireFormat.Legacy, (_, _) => new("SYNC", null));
        using var subscription = hub.Subscribe(42);
        await hub.Run(new MemoryStream(), (stream, ct) =>
        {
            DeviceTraceContext.Identify(42);
            for (var i = 0; i < 100; i++) DeviceTraceContext.Message("event", new { i });
            return Task.CompletedTask;
        }, default);
        Assert.Equal(8, Drain(subscription).Count);
        await Assert.ThrowsAsync<IOException>(async () => await subscription.Reader.Completion);
    }

    [Fact]
    public void UnreliableLegacyPositionRemainsDecodedForQualityAssessmentAtStorage()
    {
        var payload = new byte[37]; BinaryPrimitives.WriteUInt32BigEndian(payload, 404426333);
        var gps = payload.AsSpan(4); gps[0] = 4;
        new byte[] { 99, 3, 10, 4, 5, 35 }.CopyTo(gps[3..]);
        BinaryPrimitives.WriteSingleBigEndian(gps[9..], 12.03f); BinaryPrimitives.WriteSingleBigEndian(gps[13..], 77.05f);
        gps[17] = 210; gps[20] = 12;
        var wire = LegacyPacket.Frame(175, 0x12, payload);
        Assert.Equal(2099, LegacyPacket.Decode(wire.AsSpan(3)).Position().Time.Year);
        var json = JsonSerializer.SerializeToElement(LegacyTrace.Inspect(wire, true).Fields, DeviceTraceHub.Json);
        Assert.Equal(JsonValueKind.Null, json.GetProperty("decodeError").ValueKind);
        Assert.Equal(210, json.GetProperty("decoded").GetProperty("speed").GetInt32());
        Assert.Contains("2099", json.GetProperty("decoded").GetProperty("time").GetString());
    }

    [Fact]
    public void Proto2DigitsAndErrorsUseTheirOwnBlockTypes()
    {
        var wire = new PacketCodec().Encode(new Packet(1, PacketFlags.None,
            [Blocks.Digits(BlockType.Imei, "123456789012345"), Blocks.Errors([new((byte)BlockType.DateTime, OperationError.Unsupported)])]));
        var json = JsonSerializer.SerializeToElement(Proto2Trace.Inspect(wire, true).Fields, DeviceTraceHub.Json);
        Assert.Equal("123456789012345", json.GetProperty("blocks")[0].GetProperty("value").GetString());
        Assert.Equal(1, json.GetProperty("blocks")[1].GetProperty("value").GetArrayLength());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RealTeltonikaSessionTracesRegistrationSaveAndAckInOrder(bool rejectSave)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var hub = new DeviceTraceHub("teltonika", TraceWireFormat.Teltonika, TeltonikaTrace.Inspect);
        using var subscription = hub.Subscribe(42);
        var store = new Store { RejectSave = rejectSave };
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        var running = Task.Run(async () =>
        {
            using var socket = await listener.AcceptTcpClientAsync(deadline.Token);
            try { await hub.Run(socket.GetStream(), new TeltonikaSession(new CollectorTraceExtensions.TracedGpsStore(store)).Run, deadline.Token); }
            catch (EndOfStreamException) { }
            catch (InvalidDataException) when (rejectSave) { }
        });
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, deadline.Token);
        await client.GetStream().WriteAsync(new byte[] { 0, 15 }.Concat(Encoding.ASCII.GetBytes("123456789012345")).ToArray(), deadline.Token);
        var ack = new byte[1]; await client.GetStream().ReadExactlyAsync(ack, deadline.Token); Assert.Equal(1, ack[0]);
        var events = Drain(subscription);
        var avl = new byte[33]; avl[0] = 8; avl[1] = 1; avl[^1] = 1;
        BinaryPrimitives.WriteInt64BigEndian(avl.AsSpan(2), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        BinaryPrimitives.WriteInt32BigEndian(avl.AsSpan(11), 305000000);
        BinaryPrimitives.WriteInt32BigEndian(avl.AsSpan(15), 505000000); avl[23] = 5;
        var frame = new byte[avl.Length + 12]; BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(4), avl.Length);
        avl.CopyTo(frame, 8); BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(frame.Length - 4), Codec8.Crc(avl));
        await client.GetStream().WriteAsync(frame, deadline.Token);
        var count = new byte[4];
        if (rejectSave) Assert.Equal(0, await client.GetStream().ReadAsync(count, deadline.Token));
        else { await client.GetStream().ReadExactlyAsync(count, deadline.Token); Assert.Equal(1, BinaryPrimitives.ReadInt32BigEndian(count)); }
        client.Close(); await running.WaitAsync(deadline.Token); events.AddRange(Drain(subscription));
        Assert.Equal(rejectSave ? 0 : 1, store.Saved);
        Assert.Contains(events, e => e.Direction == "rx" && e.Summary.Contains("IMEI"));
        var saved = events.FindIndex(e => e.Summary.StartsWith("GPS збережено"));
        var reply = events.FindIndex(e => e.Direction == "tx" && e.Packet.GetProperty("byteCount").GetInt32() == 4);
        if (rejectSave)
        {
            Assert.Equal(-1, saved); Assert.Equal(-1, reply);
            Assert.Contains(events, e => e.Summary == "Помилка сесії" && e.Packet.GetProperty("message").GetString() == "Position write rejected");
        }
        else Assert.True(saved >= 0 && reply > saved);
    }
    private sealed class Store : IGpsStore
    {
        public int Saved;
        public bool RejectSave;
        public Task<GpsDevice?> Resolve(GpsIdentity identity, CancellationToken ct) => Task.FromResult<GpsDevice?>(new(identity, 42, 5));
        public Task Save(GpsDevice device, GpsRecord[] records, CancellationToken ct)
        {
            if (RejectSave) throw new InvalidDataException("Position write rejected");
            Saved += records.Length; return Task.CompletedTask;
        }
    }
    private static List<DeviceTraceEvent> Drain(DeviceTraceHub.Subscription subscription)
    {
        var events = new List<DeviceTraceEvent>(); while (subscription.Reader.TryRead(out var item)) events.Add(item); return events;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RelayReaderRejectsOversizedAndUnterminatedLines(bool oversized)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(oversized ? new string('x', ModuleTraceRelay.MaxLine + 1) + "\n" : "{\"broken\":"));
        using var reader = new StreamReader(stream);
        await Assert.ThrowsAsync<InvalidDataException>(() => new BoundedTraceReader(reader).Read(default));
    }
    [Fact]
    public async Task RelayReaderPreservesUnicodeAcrossBufferBoundaries()
    {
        var first = new string('Ї', 8193);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(first + "\n\nдругий\r\n"));
        using var reader = new StreamReader(stream); var lines = new BoundedTraceReader(reader);
        Assert.Equal(first, await lines.Read(default)); Assert.Equal("", await lines.Read(default));
        Assert.Equal("другий", await lines.Read(default)); Assert.Null(await lines.Read(default));
    }
}
