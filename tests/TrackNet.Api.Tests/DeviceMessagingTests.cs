using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Npgsql;
using TrackNet.Collectors.VitexLegacy;
using TrackNet.Collectors.VitexProto2;
using TrackNet.Gps;
using TrackNet.Gps.Messaging;
using Vitex.Messages;
using Vitex.Protocol;
using Vitex.Transport;
using Xunit;

namespace TrackNet.Api.Tests;

public sealed class DeviceMessagingTests
{
    private static DevicePacket Command(string device = "vitex-legacy/module/12", string code = "configuration.read") =>
        new(Guid.NewGuid(), device, null, null, null, [new CommandMessage(Guid.NewGuid(), code, [])]);

    private static DeviceMessageManager Manager(IDeviceMessageStore store) => new(store, new()
    {
        PollInterval = TimeSpan.FromMilliseconds(10), LeaseTime = TimeSpan.FromSeconds(4),
        RenewInterval = TimeSpan.FromSeconds(1), CommandTimeout = TimeSpan.FromSeconds(2)
    });

    [ManagementDatabaseFact]
    public async Task OfflineCommandsSurviveNewStoreAndConcurrentWorkersSendOnlyOnce()
    {
        await using var db = await Database.Create();
        var packet = Command();
        await db.Store.Enqueue(packet, DateTimeOffset.UtcNow.AddMinutes(1), default);
        var restarted = new PostgresDeviceMessageStore(db.Source);
        var driver = new Driver(packet.DeviceId);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var first = Manager(db.Store).RunConnected(driver, stop.Token);
        var second = Manager(restarted).RunConnected(driver, stop.Token);
        await WaitState(restarted, packet.Messages[0].Id, DeliveryState.Completed, stop.Token);
        await stop.CancelAsync();
        await ObserveCancellation(first, second);
        Assert.Equal(1, driver.Calls);
        Assert.Equal(1, (await restarted.Find(packet.Messages[0].Id, default))!.Attempts);
        var incoming = await restarted.ClaimIncoming(TimeSpan.FromSeconds(10), default);
        Assert.NotNull(incoming);
        Assert.Equal(packet.Messages[0].Id, Assert.IsType<ResultMessage>(incoming.Packet.Messages[0]).RequestId);
        Assert.True(await restarted.CompleteIncoming(incoming, default));
    }

    [ManagementDatabaseFact]
    public async Task CrashAfterClaimBecomesUnknownAndStaleOwnerCannotComplete()
    {
        await using var db = await Database.Create();
        var packet = Command();
        await db.Store.Enqueue(packet, DateTimeOffset.UtcNow.AddMinutes(1), default);
        var lease = (await db.Store.Claim(packet.DeviceId, TimeSpan.FromSeconds(10), default))!;
        await db.Sql("UPDATE tracknet_device_outbox SET lease_until=clock_timestamp()-interval '1 second'");
        var restarted = new PostgresDeviceMessageStore(db.Source);
        Assert.Null(await restarted.Claim(packet.DeviceId, TimeSpan.FromSeconds(10), default));
        Assert.Equal(DeliveryState.Unknown, (await restarted.Find(lease.Command.Id, default))!.State);
        Assert.False(await db.Store.Renew(lease, TimeSpan.FromSeconds(10), default));
        Assert.False(await db.Store.Complete(lease, CollectorMessaging.Result(packet, true), default));
        Assert.Null(await db.Store.ClaimIncoming(TimeSpan.FromSeconds(10), default));
    }

    [ManagementDatabaseFact]
    public async Task ExpiredCommandsAreNotSentAndDuplicateIdsCannotChangeMeaning()
    {
        await using var db = await Database.Create();
        var packet = Command();
        var expires = DateTimeOffset.UtcNow.AddSeconds(-1);
        await db.Store.Enqueue(packet, expires, default);
        await db.Store.Enqueue(packet, expires, default);
        await Assert.ThrowsAsync<InvalidDataException>(() => db.Store.Enqueue(packet with { DeviceId = "other" }, expires, default));
        Assert.Null(await db.Store.Claim(packet.DeviceId, TimeSpan.FromSeconds(1), default));
        Assert.Equal(DeliveryState.Expired, (await db.Store.Find(packet.Messages[0].Id, default))!.State);
    }

    [ManagementDatabaseFact]
    public async Task ResultAndCompletionRollbackTogetherOnInboxConflict()
    {
        await using var db = await Database.Create();
        var packet = Command();
        await db.Store.Enqueue(packet, DateTimeOffset.UtcNow.AddMinutes(1), default);
        var lease = (await db.Store.Claim(packet.DeviceId, TimeSpan.FromSeconds(10), default))!;
        var result = CollectorMessaging.Result(packet, true);
        await db.Store.Receive(result with { DeviceId = "conflict" }, default);
        await Assert.ThrowsAsync<InvalidDataException>(() => db.Store.Complete(lease, result, default));
        Assert.Equal(DeliveryState.Sending, (await db.Store.Find(lease.Command.Id, default))!.State);
    }

    [ManagementDatabaseFact]
    public async Task IncomingLeaseRetriesAfterCrashAndRejectsLateCompletion()
    {
        await using var db = await Database.Create();
        var result = CollectorMessaging.Result(Command(), true);
        await db.Store.Receive(result, default);
        await db.Store.Receive(result, default);
        var old = (await db.Store.ClaimIncoming(TimeSpan.FromSeconds(10), default))!;
        Assert.Null(await db.Store.ClaimIncoming(TimeSpan.FromSeconds(10), default));
        await db.Sql("UPDATE tracknet_device_inbox SET lease_until=clock_timestamp()-interval '1 second'");
        var recovered = (await new PostgresDeviceMessageStore(db.Source).ClaimIncoming(TimeSpan.FromSeconds(10), default))!;
        Assert.Equal(old.Packet.Id, recovered.Packet.Id);
        Assert.False(await db.Store.CompleteIncoming(old, default));
        Assert.True(await db.Store.CompleteIncoming(recovered, default));
        Assert.Null(await db.Store.ClaimIncoming(TimeSpan.FromSeconds(10), default));
    }

    [ManagementDatabaseFact]
    public async Task UnconfirmedSendIsUnknownNotReplayedAndUnsupportedCommandNeverReachesDriver()
    {
        await using var db = await Database.Create();
        var packet = Command();
        var unsupported = Command(code: "restart");
        await db.Store.Enqueue(unsupported, DateTimeOffset.UtcNow.AddMinutes(1), default);
        await db.Store.Enqueue(packet, DateTimeOffset.UtcNow.AddMinutes(1), default);
        var driver = new Driver(packet.DeviceId) { LoseReply = true };
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAsync<IOException>(() => Manager(db.Store).RunConnected(driver, stop.Token));
        Assert.Equal(1, driver.Calls);
        Assert.Equal(DeliveryState.Unknown, (await db.Store.Find(packet.Messages[0].Id, default))!.State);
        Assert.Equal(DeliveryState.Failed, (await db.Store.Find(unsupported.Messages[0].Id, default))!.State);
        Assert.Null(await db.Store.Claim(packet.DeviceId, TimeSpan.FromSeconds(1), default));
    }

    [ManagementDatabaseFact]
    public async Task RealLegacyConnectionDispatchesQueuedCommandAfterRegistration()
    {
        await using var db = await Database.Create();
        var packet = Command();
        await db.Store.Enqueue(packet, DateTimeOffset.UtcNow.AddMinutes(1), default);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var gps = new GpsStore();
        var registry = new CollectorConnections();
        var server = Task.Run(async () =>
        {
            using var socket = await listener.AcceptTcpClientAsync(stop.Token);
            try { await new LegacySession(gps, registry, messages: Manager(db.Store)).Run(socket.GetStream(), stop.Token); }
            catch (EndOfStreamException) { }
        });
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, stop.Token);
        var stream = client.GetStream();
        var configuration = VitexLegacyTests.ConfigurationFrame();
        await stream.WriteAsync(configuration, stop.Token);
        var request = await ReadFrame(stream, stop.Token);
        Assert.Equal(0x0c, request[4]);
        // The reply carries the request number, not the unsolicited registration number.
        await stream.WriteAsync(LegacyPacket.Frame(request[3], 0x0d, configuration.AsSpan(5, configuration.Length - 7)), stop.Token);
        await WaitState(db.Store, packet.Messages[0].Id, DeliveryState.Completed, stop.Token);
        client.Close();
        await server.WaitAsync(stop.Token);
        Assert.Empty(registry.Snapshot());
    }

    [ManagementDatabaseFact]
    public async Task LegacyReconnectClosesOldSocketAndDispatchesOnlyToReplacement()
    {
        await using var db = await Database.Create();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var ct = stop.Token;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = (IPEndPoint)listener.LocalEndpoint;
        var registry = new CollectorConnections();
        var session = new LegacySession(new GpsStore(), registry, messages: Manager(db.Store));
        async Task Serve()
        {
            using var socket = await listener.AcceptTcpClientAsync(ct);
            try { await session.Run(socket.GetStream(), ct); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            catch (EndOfStreamException) { }
        }

        var configuration = VitexLegacyTests.ConfigurationFrame();
        var first = Serve();
        using var old = new TcpClient();
        await old.ConnectAsync(endpoint, ct);
        await old.GetStream().WriteAsync(configuration, ct);
        var sent = Command();
        await db.Store.Enqueue(sent, DateTimeOffset.UtcNow.AddMinutes(1), ct);
        Assert.Equal(0x0c, (await ReadFrame(old.GetStream(), ct))[4]);

        var second = Serve();
        using var replacement = new TcpClient();
        await replacement.ConnectAsync(endpoint, ct);
        var stream = replacement.GetStream();
        await stream.WriteAsync(configuration, ct);
        await first.WaitAsync(ct);
        Assert.Equal(0, await old.GetStream().ReadAsync(new byte[1], ct));
        Assert.Equal(new[] { 12 }, registry.Snapshot());
        await WaitState(db.Store, sent.Messages[0].Id, DeliveryState.Unknown, ct);

        var next = Command();
        await db.Store.Enqueue(next, DateTimeOffset.UtcNow.AddMinutes(1), ct);
        var request = await ReadFrame(stream, ct);
        Assert.Equal(0x0c, request[4]);
        await stream.WriteAsync(LegacyPacket.Frame(request[3], 0x0d, configuration.AsSpan(5, configuration.Length - 7)), ct);
        await WaitState(db.Store, next.Messages[0].Id, DeliveryState.Completed, ct);
        replacement.Close();
        await second.WaitAsync(ct);
        Assert.Empty(registry.Snapshot());
    }

    [Theory]
    [InlineData(20, 10)]
    [InlineData(0, 0)]
    public async Task LegacyAcceptsGpsAfterSilenceBeyondFormerSyncDeadline(ushort moving, ushort stopped)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(80));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var registry = new CollectorConnections();
        var server = Task.Run(async () =>
        {
            using var socket = await listener.AcceptTcpClientAsync(stop.Token);
            try { await new LegacySession(new GpsStore(), registry,
                heartbeatOptions: new() { AnswerWaitTime = TimeSpan.FromMilliseconds(150) }).Run(socket.GetStream(), stop.Token); }
            catch (EndOfStreamException) { }
        });
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, stop.Token);
        var stream = client.GetStream();
        var configuration = VitexLegacyTests.ConfigurationFrame();
        var payload = configuration.AsSpan(5, configuration.Length - 7).ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(9 + 73), 1);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(9 + 5), moving);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(9 + 7), stopped);
        payload[9] = 1; // Device-provided TimeWait overrides the 150ms bootstrap setting.
        await stream.WriteAsync(LegacyPacket.Frame(1, 13, payload), stop.Token);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        // The ACK renews the receive deadline without moving the 50s outbound SYNC.
        await Task.Delay(20000, stop.Token);
        await stream.WriteAsync(LegacyPacket.Frame(42, 0, new byte[] { 0, 0, 0, 123, 0 }), stop.Token);
        Assert.Equal(2, (await ReadFrame(stream, stop.Token))[4]);
        Assert.InRange(timer.Elapsed.TotalSeconds, 49, 54.9);
        // Leave the link completely silent past the former six-second reply deadline.
        await Task.Delay(7000, stop.Token);
        Assert.False(server.IsCompleted);
        for (var i = 0; i < 4; i++)
        {
            await Task.Delay(400, stop.Token);
            await stream.WriteAsync(Convert.FromHexString((string)VitexLegacyTests.Vectors.Last()[0]), stop.Token);
            Assert.Equal(0, (await ReadFrame(stream, stop.Token))[4]); // Each GPS receives ACK.
            Assert.False(server.IsCompleted);
        }
        Assert.True(registry.Snapshot().Any());
        client.Close();
        await server;
        Assert.Empty(registry.Snapshot());
    }

    [ManagementDatabaseFact]
    public async Task RealProto2ConnectionUsesItsOwnRequestReplyProtocol()
    {
        await using var db = await Database.Create();
        var command = Command("vitex-proto2/module/12", "time.read");
        await db.Store.Enqueue(command, DateTimeOffset.UtcNow.AddMinutes(1), default);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var server = Task.Run(async () =>
        {
            using var socket = await listener.AcceptTcpClientAsync(stop.Token);
            try { await new VitexReceiver(new GpsStore(), messages: Manager(db.Store)).Run(socket.GetStream(), stop.Token); }
            catch (EndOfStreamException) { }
        });
        await using (var client = await PacketConnection.ConnectTcpAsync("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port, ct: stop.Token))
        {
            await client.SendAsync(new(1, PacketFlags.WaitAnswer, [Blocks.Registration(new(123, 0x21, 1, 1, 0))]), TimeSpan.FromSeconds(2), stop.Token);
            var auth = await client.ReceiveAsync(TimeSpan.FromSeconds(2), stop.Token);
            Assert.Equal(AuthorizationResult.Accepted, Blocks.ReadAuthorization(auth.Blocks.Single(b => b.Type == 2)));
            var request = await client.ReceiveAsync(TimeSpan.FromSeconds(2), stop.Token);
            Assert.Contains(request.Blocks, block => block.Type == (byte)BlockType.QueryData);
            await client.SendAsync(request.Reply([Blocks.Time(DateTimeOffset.UtcNow)]), TimeSpan.FromSeconds(2), stop.Token);
            await WaitState(db.Store, command.Messages[0].Id, DeliveryState.Completed, stop.Token);
        }
        await server.WaitAsync(stop.Token);
    }

    [ManagementDatabaseFact]
    public async Task TelemetryInboxDeduplicatesAndDoesNotStoreUnassignedDevices()
    {
        await using var db = await Database.Create();
        await db.Sql("""
            ALTER TABLE module ADD COLUMN serial_no text, ADD COLUMN imei text, ADD COLUMN update_time timestamp;
            INSERT INTO module(id,serial_no,accept_data) VALUES(12,'123',true);
            CREATE TABLE mobile(module_id int);
            CREATE TABLE vehicle(id int primary key,module_id int,latest_pos_time timestamp,latitude numeric,longitude numeric,speed int,direction int);
            INSERT INTO vehicle(id,module_id) VALUES(34,NULL);
            CREATE TABLE position(time timestamp,mobile_id int,state int,latitude numeric,longitude numeric,speed int,direction int,sattelits int,distance int,digital_im int,digital_is int,digital_os int,analog_is1 int,analog_is2 int,analog_is3 int);
            CREATE TABLE position_y2026m1() INHERITS(position);
            """);
        var store = new PostgresGpsStore(db.Source, TimeZoneInfo.Utc, createPartitions: false, messagingProtocol: "vitex-legacy");
        var device = new GpsDevice(new(IdentityKind.SerialNumber, "123"), 12, 34);
        var record = LegacyPacket.Decode(Convert.FromHexString((string)VitexLegacyTests.Vectors.Last()[0]).AsSpan(3)).Position();
        await store.Save(device with { VehicleId = null }, [record], default);
        Assert.Null(await db.Store.ClaimIncoming(TimeSpan.FromSeconds(10), default));
        await db.Sql("UPDATE vehicle SET module_id=12 WHERE id=34");
        await store.Save(device, [record], default);
        await store.Save(device, [record], default);
        var received = (await db.Store.ClaimIncoming(TimeSpan.FromSeconds(10), default))!;
        Assert.Equal("gps.position", Assert.IsType<EventMessage>(received.Packet.Messages[0]).Code);
        Assert.Null(await db.Store.ClaimIncoming(TimeSpan.FromSeconds(10), default));
        await db.Store.CompleteIncoming(received, default);
        // A queue failure must roll back positions/IO as well, never ACK half a packet.
        await db.Sql("DELETE FROM position; DELETE FROM tracknet_gps_io; UPDATE tracknet_device_inbox SET payload='{}'::jsonb");
        await Assert.ThrowsAsync<InvalidDataException>(() => store.Save(device, [record], default));
        await using var count = db.Source.CreateCommand("SELECT (SELECT count(*) FROM position)+(SELECT count(*) FROM tracknet_gps_io)");
        Assert.Equal(0L, await count.ExecuteScalarAsync());
    }

    private static async Task<byte[]> ReadFrame(Stream stream, CancellationToken ct)
    {
        var header = new byte[3];
        await stream.ReadExactlyAsync(header, ct);
        var body = new byte[BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(1))];
        await stream.ReadExactlyAsync(body, ct);
        return [..header, ..body];
    }

    private static async Task WaitState(IDeviceMessageStore store, Guid id, DeliveryState expected, CancellationToken ct)
    {
        while ((await store.Find(id, ct))?.State != expected) await Task.Delay(10, ct);
    }

    private static async Task ObserveCancellation(params Task[] tasks)
    {
        foreach (var task in tasks) try { await task; } catch (OperationCanceledException) { }
    }

    private sealed class Driver(string id) : IDeviceCommandSession
    {
        public string DeviceId => id;
        public DeviceCapabilities Capabilities => CollectorMessaging.ReadCapabilities("configuration.read");
        public int Calls;
        public bool LoseReply;
        public async Task<DevicePacket> Execute(DevicePacket command, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            await Task.Delay(30, ct);
            if (LoseReply) throw new IOException("Disconnected after send");
            return CollectorMessaging.Result(command, true);
        }
    }

    private sealed class GpsStore : IGpsStore
    {
        public Task<GpsDevice?> Resolve(GpsIdentity identity, CancellationToken ct) => Task.FromResult<GpsDevice?>(new(identity, 12, 34));
        public Task Save(GpsDevice device, GpsRecord[] records, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class Database(NpgsqlDataSource source, string adminConnection, string name) : IAsyncDisposable
    {
        public NpgsqlDataSource Source => source;
        public PostgresDeviceMessageStore Store { get; } = new(source);
        public static async Task<Database> Create()
        {
            var connection = Environment.GetEnvironmentVariable("TRACKNET_TEST_CONNECTION")!;
            var name = "tracknet_messages_test_" + Guid.NewGuid().ToString("N");
            await using var admin = NpgsqlDataSource.Create(connection);
            await using (var command = admin.CreateCommand("CREATE DATABASE " + name)) await command.ExecuteNonQueryAsync();
            var settings = new NpgsqlConnectionStringBuilder(connection) { Database = name, Pooling = false };
            var db = new Database(NpgsqlDataSource.Create(settings.ConnectionString), connection, name);
            await db.Sql("CREATE TABLE public.module(id integer PRIMARY KEY)");
            await db.Store.Initialize(default);
            return db;
        }
        public async Task Sql(string sql)
        {
            await using var command = source.CreateCommand(sql);
            await command.ExecuteNonQueryAsync();
        }
        public async ValueTask DisposeAsync()
        {
            await source.DisposeAsync();
            await using var admin = NpgsqlDataSource.Create(adminConnection);
            await using var command = admin.CreateCommand("DROP DATABASE " + name + " WITH (FORCE)");
            await command.ExecuteNonQueryAsync();
        }
    }
}
