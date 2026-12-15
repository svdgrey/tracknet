using System.Buffers.Binary;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using TrackNet.Collectors.Automate;
using TrackNet.Gps;
using TrackNet.Gps.Messaging;
using Vitex.Automate;
using Vitex.Messages;
using Xunit;

namespace TrackNet.Api.Tests;

[Collection("Database")]
public sealed class AutomateCollectorTests
{
    [ManagementDatabaseFact]
    public Task RegistrationReplacesOldSocket() => Database(async (source, persistence, queue) =>
    {
        await Execute(source, "INSERT INTO module(id,serial_no,state) VALUES(12,'305419896',true)");
        var connections = new CollectorConnections();
        var receiver = Receiver(Registry(source), persistence, queue, connections);
        await ModuleConnectionsTests.VerifyReconnect(connections, 12, receiver.Run, async (stream, ct) =>
        {
            await stream.WriteAsync(Encode(Register()), ct);
            Assert.Equal(AutomatePacketType.Authorization, (await Reader(stream).ReadAsync(ct)).Type);
        });
    });

    [Fact]
    public void ClockAndControlModelMustBeExplicit()
    {
        Assert.Throws<InvalidOperationException>(() => new AutomateOptions().SessionOptions());
        Assert.Throws<InvalidOperationException>(() => new AutomateOptions { DeviceTimeZone = "UTC", WireProfile = "Guess" }.SessionOptions());
        Assert.Throws<InvalidOperationException>(() => new AutomateOptions { DeviceTimeZone = "UTC", OutputControlModels = [255] }.SessionOptions());
        Assert.Empty(new AutomateOptions { DeviceTimeZone = "UTC" }.OutputControlModels);
    }

    [ManagementDatabaseFact]
    public Task RegistrationAdoptsOldModuleAndStoresDetachedStatusesWithoutGps() => Database(async (source, persistence, queue) =>
    {
        await Execute(source, "INSERT INTO module(id,serial_no,state) VALUES(12,'305419896',true); INSERT INTO mobile(module_id) VALUES(12)");
        var connections = new CollectorConnections();
        var registry = Registry(source);
        var receiver = Receiver(registry, persistence, queue, connections);
        await OtherCollectorRegistrationTests.Exchange(receiver.Run, async (stream, ct) =>
        {
            var reader = Reader(stream);
            var registration = Register();
            foreach (var value in Encode(registration)) await stream.WriteAsync(new[] { value }, ct);
            Assert.Equal(AutomatePacketType.Authorization, (await reader.ReadAsync(ct)).Type);
            await Until(async () => connections.Snapshot().Contains(12));
            var status = Status();
            await stream.WriteAsync(Encode(status), ct);
            Assert.Equal(240, (await reader.ReadAsync(ct)).Number);
            await stream.WriteAsync(Encode(status), ct);
            await reader.ReadAsync(ct);
            Assert.Equal(2L, await Scalar(source, "SELECT count(*) FROM tracknet_device_inbox"));
            Assert.Equal("Vitex:ВРД 06.010 2.00:2.86:357804042633377", await Scalar(source,
                "SELECT manufacturer || ':' || device_name || ':' || version || ':' || imei FROM module WHERE id=12"));
            Assert.Equal(true, await Scalar(source, "SELECT update_time IS NOT NULL FROM module WHERE id=12"));
            Assert.Equal(true, await Scalar(source, "SELECT to_regclass('public.position') IS NULL"));
            Assert.Equal("4294967295", await Scalar(source,
                "SELECT payload #>> '{messages,1,values,analogInput0.raw}' FROM tracknet_device_inbox WHERE payload->'messages'->0->>'code'='automate.status'"));
            var identity = new GpsIdentity(IdentityKind.SerialNumber, "305419896", "Vitex", "ВРД 06.010 2.00");
            Assert.NotNull(await registry.Resolve(identity, ct));
            // Existing GPS-only binding rules are still enforced for GPS collectors.
            Assert.Null(await new PostgresGpsStore(source, TimeZoneInfo.Utc).Resolve(identity, ct));
            await stream.WriteAsync(Encode(Status(disconnect: true)), ct);
            await reader.ReadAsync(ct);
            Assert.Equal(0, await stream.ReadAsync(new byte[1], ct));
        });
        Assert.Empty(connections.Snapshot());
        Assert.Equal(1L, await Scalar(source, "SELECT count(*) FROM module"));
    });

    [ManagementDatabaseFact]
    public Task QueuedCommandWaitsForRegistrationAndDeviceReply() => Database(async (source, persistence, queue) =>
    {
        await Execute(source, "INSERT INTO module(id,serial_no,state) VALUES(12,'305419896',false)");
        var manager = new DeviceMessageManager(queue);
        var command = Command(12);
        await manager.Enqueue(command, DateTimeOffset.UtcNow.AddMinutes(1));
        var connections = new CollectorConnections();
        var receiver = Receiver(Registry(source), persistence, queue, connections, allowOutputs: true);
        await OtherCollectorRegistrationTests.Exchange(receiver.Run, async (stream, ct) =>
        {
            var reader = Reader(stream);
            await stream.WriteAsync(Encode(Register()), ct);
            Assert.Equal(AutomatePacketType.Authorization, (await reader.ReadAsync(ct)).Type);
            var sent = await reader.ReadAsync(ct);
            Assert.Equal(AutomatePacketType.SetOutputs, sent.Type);
            Assert.Equal(new byte[] { 1, 3, 0 }, sent.Data);
            Assert.Equal("Sending", await Scalar(source, "SELECT state FROM tracknet_device_outbox"));
            await stream.WriteAsync(Encode(AutomateCodec.Acknowledgement(sent.Number, 0, AutomateWireProfile.V2p)), ct);
            await Until(async () => Equals("Completed", await Scalar(source, "SELECT state FROM tracknet_device_outbox")));
            var stored = await queue.Find(command.Messages[0].Id, ct);
            Assert.Equal(DeliveryState.Completed, stored!.State);
            Assert.Equal(1, stored.Attempts);
            Assert.Equal(1L, await Scalar(source, "SELECT count(*) FROM tracknet_device_inbox WHERE payload->'messages'->0->>'type'='result'"));
            await stream.WriteAsync(Encode(Status(disconnect: true)), ct);
            await reader.ReadAsync(ct);
        });
        Assert.Empty(connections.Snapshot());
    });

    [ManagementDatabaseFact]
    public Task DisconnectionDoesNotReplayDispatchedCommand() => Database(async (source, persistence, queue) =>
    {
        await Execute(source, "INSERT INTO module(id,serial_no,state) VALUES(12,'305419896',false)");
        var request = Command(12);
        await new DeviceMessageManager(queue).Enqueue(request, DateTimeOffset.UtcNow.AddMinutes(1));
        var receiver = Receiver(Registry(source), persistence, queue, new(), allowOutputs: true);
        await OtherCollectorRegistrationTests.Exchange(receiver.Run, async (stream, ct) =>
        {
            var reader = Reader(stream);
            await stream.WriteAsync(Encode(Register()), ct);
            await reader.ReadAsync(ct);
            Assert.Equal(AutomatePacketType.SetOutputs, (await reader.ReadAsync(ct)).Type);
            // Exchange closes the client before the device confirms execution.
        });
        Assert.Equal(DeliveryState.Unknown, (await queue.Find(request.Messages[0].Id, default))!.State);
        Assert.Null(await queue.Claim("vitex-automate/module/12", TimeSpan.FromSeconds(60), default));
    });

    [ManagementDatabaseFact]
    public Task DisabledModuleIsRejectedAndDisablingConnectedModulePreventsAck() => Database(async (source, persistence, queue) =>
    {
        await Execute(source, "INSERT INTO module(id,serial_no,state,accept_data) VALUES(12,'305419896',false,false)");
        var connections = new CollectorConnections();
        var receiver = Receiver(Registry(source), persistence, queue, connections);
        await Assert.ThrowsAsync<InvalidDataException>(() => OtherCollectorRegistrationTests.Exchange(receiver.Run, async (stream, ct) =>
        {
            await stream.WriteAsync(Encode(Register()), ct);
            Assert.Equal(0, await stream.ReadAsync(new byte[1], ct));
        }));
        Assert.Equal(0L, await Scalar(source, "SELECT count(*) FROM tracknet_device_inbox"));
        await Execute(source, "UPDATE module SET accept_data=true");
        await Assert.ThrowsAsync<InvalidDataException>(() => OtherCollectorRegistrationTests.Exchange(receiver.Run, async (stream, ct) =>
        {
            var reader = Reader(stream);
            await stream.WriteAsync(Encode(Register()), ct);
            await reader.ReadAsync(ct);
            await Execute(source, "UPDATE module SET accept_data=false");
            await stream.WriteAsync(Encode(Status()), ct);
            Assert.Equal(0, await stream.ReadAsync(new byte[1], ct));
        }));
        Assert.Empty(connections.Snapshot());
        Assert.Equal(1L, await Scalar(source, "SELECT count(*) FROM tracknet_device_inbox")); // passport only
    });

    [ManagementDatabaseFact]
    public Task StorageFailureDoesNotConfirmStatus() => Database(async (source, persistence, queue) =>
    {
        var connections = new CollectorConnections();
        var receiver = Receiver(Registry(source), persistence, queue, connections);
        await Assert.ThrowsAsync<PostgresException>(() => OtherCollectorRegistrationTests.Exchange(receiver.Run, async (stream, ct) =>
        {
            var reader = Reader(stream);
            await stream.WriteAsync(Encode(Register()), ct);
            await reader.ReadAsync(ct);
            await Execute(source, "ALTER TABLE module DROP COLUMN update_time");
            await stream.WriteAsync(Encode(Status()), ct);
            Assert.Equal(0, await stream.ReadAsync(new byte[1], ct));
        }));
        Assert.Equal(1L, await Scalar(source, "SELECT count(*) FROM tracknet_device_inbox")); // STATUS insert rolled back
        Assert.Empty(connections.Snapshot());
    });

    [ManagementDatabaseFact]
    public Task ControlIsDisabledByDefaultAndProtocolQueuesAreIsolated() => Database(async (source, persistence, queue) =>
    {
        await Execute(source, "INSERT INTO module(id,serial_no,state) VALUES(12,'305419896',false)");
        var manager = new DeviceMessageManager(queue);
        var automate = Command(12);
        var gps = Command(12) with { DeviceId = "vitex-legacy/module/12" };
        await manager.Enqueue(automate, DateTimeOffset.UtcNow.AddMinutes(1));
        await manager.Enqueue(gps, DateTimeOffset.UtcNow.AddMinutes(1));
        var receiver = Receiver(Registry(source), persistence, queue, new());
        await OtherCollectorRegistrationTests.Exchange(receiver.Run, async (stream, ct) =>
        {
            var reader = Reader(stream);
            await stream.WriteAsync(Encode(Register()), ct);
            await reader.ReadAsync(ct);
            await Until(async () => (await queue.Find(automate.Messages[0].Id, ct))!.State == DeliveryState.Failed);
            Assert.Equal(DeliveryState.Queued, (await queue.Find(gps.Messages[0].Id, ct))!.State);
            await stream.WriteAsync(Encode(Status(disconnect: true)), ct);
            Assert.Equal(AutomatePacketType.Ack, (await reader.ReadAsync(ct)).Type);
        });
    });

    private static async Task Database(Func<NpgsqlDataSource, AutomatePersistence, PostgresDeviceMessageStore, Task> test)
    {
        await OtherCollectorRegistrationTests.Database(async source =>
        {
            await Execute(source, "ALTER TABLE module DROP COLUMN manufacturer, DROP COLUMN device_name, DROP COLUMN accept_data; ALTER TABLE module ADD COLUMN update_time timestamp");
            var persistence = new AutomatePersistence(source);
            await persistence.Initialize(default);
            await persistence.Initialize(default); // additive startup is repeatable on an old schema
            var queue = new PostgresDeviceMessageStore(source);
            await queue.Initialize(default);
            await test(source, persistence, queue);
        });
    }

    private static IDeviceRegistry Registry(NpgsqlDataSource source) => new PostgresGpsStore(source,
        TimeZoneInfo.Utc, createPartitions: false, registrationScope: DeviceRegistrationScope.AllModules);
    private static AutomateReceiver Receiver(IDeviceRegistry registry, AutomatePersistence persistence,
        PostgresDeviceMessageStore queue, CollectorConnections connections, bool allowOutputs = false) => new(
            registry, persistence, new DeviceMessageManager(queue, new() { PollInterval = TimeSpan.FromMilliseconds(10) }),
            connections, new() { DeviceTimeZone = "UTC", OutputControlModels = allowOutputs ? [2] : [] },
            NullLogger<AutomateReceiver>.Instance);
    private static AutomateFrameReader Reader(Stream stream) => new(stream,
        new AutomateOptions { DeviceTimeZone = "UTC" }.SessionOptions());
    private static byte[] Encode(AutomateFrame frame) => AutomateCodec.Encode(frame, AutomateWireProfile.V2p);
    private static AutomateFrame Register() => new(201, AutomatePacketType.Register,
        Convert.FromHexString("12345678357804042633377F0202000256020000003C"));
    private static AutomateFrame Status(bool disconnect = false)
    {
        var data = new byte[77];
        BinaryPrimitives.WriteUInt16BigEndian(data, (ushort)(disconnect ? 0x8200 : 0x0200));
        new byte[] { 26, 12, 9, 10, 11, 12 }.CopyTo(data, 4);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(13), uint.MaxValue);
        return new(240, AutomatePacketType.Status, data);
    }
    private static DevicePacket Command(int module) => new(Guid.NewGuid(), $"vitex-automate/module/{module}", null, null, null,
        [new CommandMessage(Guid.NewGuid(), "outputs.digital.set", new()
        {
            ["value"] = new(MessageValueType.Number, JsonSerializer.SerializeToElement(1)),
            ["mask"] = new(MessageValueType.Number, JsonSerializer.SerializeToElement(3))
        })]);
    private static async Task Execute(NpgsqlDataSource source, string sql)
    {
        await using var command = source.CreateCommand(sql);
        await command.ExecuteNonQueryAsync();
    }
    private static async Task<object?> Scalar(NpgsqlDataSource source, string sql)
    {
        await using var command = source.CreateCommand(sql);
        return await command.ExecuteScalarAsync();
    }
    private static async Task Until(Func<Task<bool>> predicate)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (!await predicate())
        {
            if (DateTimeOffset.UtcNow > deadline) throw new TimeoutException("Collector did not reach expected state.");
            await Task.Delay(10);
        }
    }
}
