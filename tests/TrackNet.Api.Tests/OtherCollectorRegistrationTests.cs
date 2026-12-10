using System.Net;
using System.Net.Sockets;
using System.Text;
using Npgsql;
using TrackNet.Collectors.Teltonika;
using TrackNet.Collectors.VitexLegacy;
using TrackNet.Gps;
using Xunit;

namespace TrackNet.Api.Tests;

[Collection("Database")]
public sealed class OtherCollectorRegistrationTests
{
    internal static string ConnectionString(NpgsqlDataSource source) => new NpgsqlConnectionStringBuilder(
        Environment.GetEnvironmentVariable("TRACKNET_TEST_CONNECTION"))
    {
        Database = new NpgsqlConnectionStringBuilder(source.ConnectionString).Database,
        Pooling = false
    }.ConnectionString;

    internal static async Task Database(Func<NpgsqlDataSource, Task> test)
    {
        var settings = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("TRACKNET_TEST_CONNECTION")) { Pooling = false };
        var name = "tracknet_registration_test_" + Guid.NewGuid().ToString("N");
        await using var admin = new NpgsqlConnection(settings.ConnectionString); await admin.OpenAsync();
        await using (var create = new NpgsqlCommand("CREATE DATABASE " + name, admin)) await create.ExecuteNonQueryAsync();
        try
        {
            settings.Database = name;
            await using var source = NpgsqlDataSource.Create(settings.ConnectionString);
            await using (var setup = source.CreateCommand("""
                CREATE TABLE module(id serial primary key, serial_no text, imei text, state bool NOT NULL,
                    accept_data bool NOT NULL DEFAULT true, manufacturer varchar(200), device_name varchar(200), version text);
                CREATE TABLE mobile(module_id int);
                CREATE TABLE vehicle(id int primary key,module_id int);
                """)) await setup.ExecuteNonQueryAsync();
            await test(source);
        }
        finally
        {
            await using var drop = new NpgsqlCommand("DROP DATABASE " + name + " WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }

    internal static async Task Exchange(Func<Stream, CancellationToken, Task> run, Func<NetworkStream, CancellationToken, Task> client)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        var server = Task.Run(async () =>
        {
            using var socket = await listener.AcceptTcpClientAsync(deadline.Token);
            try { await run(socket.GetStream(), deadline.Token); }
            catch (EndOfStreamException) { }
        });
        try
        {
            using var socket = new TcpClient();
            await socket.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, deadline.Token);
            await client(socket.GetStream(), deadline.Token);
        }
        finally { deadline.Cancel(); }
        try { await server; } catch (OperationCanceledException) when (deadline.IsCancellationRequested) { }
    }

    [ManagementDatabaseFact]
    public Task TeltonikaCreatesByImeiAndPreservesKnownPassportAndDisabledState() => Database(async source =>
    {
        var store = new PostgresGpsStore(source, TimeZoneInfo.Utc);
        var registry = new CollectorConnections();
        var session = new TeltonikaSession(store, registry);
        async Task Connect(byte expected, string imei = "123456789012345") => await Exchange(session.Run, async (stream, ct) =>
        {
            await stream.WriteAsync(new byte[] { 0, 15 }, ct);
            foreach (var b in Encoding.ASCII.GetBytes(imei)) await stream.WriteAsync(new byte[] { b }, ct);
            var answer = new byte[1]; await stream.ReadExactlyAsync(answer, ct); Assert.Equal(expected, answer[0]);
            if (expected == 1)
            {
                var frame = Convert.FromHexString("000000000000003608010000016B40D8EA30010000000000000000000000000000000105021503010101425E0F01F10000601A014E0000000000000000010000C7CF");
                await stream.WriteAsync(frame, ct);
                var ack = new byte[4]; await stream.ReadExactlyAsync(ack, ct); Assert.Equal(new byte[] { 0, 0, 0, 1 }, ack);
            }
        });
        await Connect(1); Assert.Empty(registry.Snapshot());
        await using (var read = source.CreateCommand("SELECT manufacturer,device_name,version,serial_no FROM module"))
        await using (var reader = await read.ExecuteReaderAsync())
        {
            Assert.True(await reader.ReadAsync()); Assert.Equal("Teltonika", reader.GetString(0));
            Assert.True(reader.IsDBNull(1)); Assert.True(reader.IsDBNull(2)); Assert.True(reader.IsDBNull(3));
        }
        var identity = new GpsIdentity(IdentityKind.Imei, "123456789012345");
        var original = await store.Resolve(identity, default);
        var concurrent = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => store.Register(identity, new("Teltonika", null, null), default)));
        Assert.All(concurrent, d => Assert.Equal(original, d));
        await using (var enrich = source.CreateCommand("UPDATE module SET serial_no='known-serial',device_name='FMB120',version='known-fw'")) await enrich.ExecuteNonQueryAsync();
        await Connect(1);
        await using (var check = source.CreateCommand("SELECT serial_no || ':' || device_name || ':' || version FROM module"))
            Assert.Equal("known-serial:FMB120:known-fw", await check.ExecuteScalarAsync());
        await using (var disable = source.CreateCommand("UPDATE module SET accept_data=false")) await disable.ExecuteNonQueryAsync();
        await Connect(0);
        await Connect(0, "12345678901234X");
        await using (var count = source.CreateCommand("SELECT count(*) FROM module")) Assert.Equal(1L, await count.ExecuteScalarAsync());
    });

    [ManagementDatabaseFact]
    public Task LegacyRequestsPassportBeforeAckAndRegistersWithoutWritingDetachedGps() => Database(async source =>
    {
        var store = new PostgresGpsStore(source, TimeZoneInfo.Utc);
        var registry = new CollectorConnections();
        var session = new LegacySession(store, registry);
        async Task Connect(ushort firmware) => await Exchange(session.Run, async (stream, ct) =>
        {
            var gps = Convert.FromHexString((string)VitexLegacyTests.Vectors.Last()[0]);
            foreach (var b in gps) await stream.WriteAsync(new byte[] { b }, ct);
            var query = new byte[7]; await stream.ReadExactlyAsync(query, ct);
            Assert.Equal(LegacyPacket.Frame(1, 0x0c, []), query); // Not a premature GPS acknowledgement.
            await using (var count = source.CreateCommand("SELECT count(*) FROM module"))
                Assert.Equal(firmware == 0x253 ? 0L : 1L, await count.ExecuteScalarAsync());
            await stream.WriteAsync(VitexLegacyTests.ConfigurationFrame(firmware, "123456789012345"), ct);
            var ack = new byte[12]; await stream.ReadExactlyAsync(ack, ct);
            Assert.Equal(LegacyPacket.Frame(128, 0, new byte[5]), ack);
        });
        await Connect(0x253); Assert.Empty(registry.Snapshot());
        var device = await store.Resolve(new(IdentityKind.Imei, "123456789012345"), default);
        Assert.NotNull(device); Assert.Null(device.VehicleId);
        await Connect(0x254);
        Assert.Equal(device, await store.Resolve(device.Identity, default));
        await using (var read = source.CreateCommand("SELECT manufacturer || ':' || device_name || ':' || serial_no || ':' || version FROM module"))
            Assert.Equal("Vitex:ВРД Legacy 1.37:123:2.84", await read.ExecuteScalarAsync());
        await using (var disable = source.CreateCommand("UPDATE module SET accept_data=false")) await disable.ExecuteNonQueryAsync();
        await Assert.ThrowsAsync<InvalidDataException>(() => Exchange(session.Run, async (stream, ct) =>
        {
            await stream.WriteAsync(VitexLegacyTests.ConfigurationFrame(0x255, "123456789012345"), ct);
            Assert.Equal(0, await stream.ReadAsync(new byte[1], ct));
        }));
        await using (var read = source.CreateCommand("SELECT version FROM module")) Assert.Equal("2.84", await read.ExecuteScalarAsync());
    });
}
