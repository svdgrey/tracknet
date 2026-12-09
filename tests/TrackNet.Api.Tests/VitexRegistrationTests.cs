using System.Net;
using System.Net.Sockets;
using Npgsql;
using TrackNet.Collectors.VitexProto2;
using TrackNet.Gps;
using Vitex.Protocol;
using Vitex.Transport;
using Xunit;

namespace TrackNet.Api.Tests;

[Collection("Database")]
public sealed class VitexRegistrationTests
{
    [Theory]
    [InlineData(0x21, "02.021")]
    [InlineData(0x41, "06.017E")]
    [InlineData(0x01, "Proto2 0x01")]
    [InlineData(0xC0, "05.38")]
    [InlineData(0xFF, "Proto2 0xFF")]
    public void PassportUsesDocumentedModelAndLosslessNumericVersions(byte code, string model)
    {
        var details = VitexReceiver.DeviceDetails(new(123, code, 65535, 513, 0));
        Assert.Equal(new GpsDeviceDetails("Vitex", model + " (HW 65535)", "513"), details);
    }

    [ManagementDatabaseFact]
    public async Task RegistrationCreatesOnceRefreshesPassportAndHonorsDisabledAndAmbiguousIdentities()
    {
        var settings = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("TRACKNET_TEST_CONNECTION")) { Pooling = false };
        var name = "tracknet_registration_test_" + Guid.NewGuid().ToString("N");
        await using var admin = new NpgsqlConnection(settings.ConnectionString);
        await admin.OpenAsync();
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
            var store = new PostgresGpsStore(source, TimeZoneInfo.Utc);
            var identity = new GpsIdentity(IdentityKind.SerialNumber, "00000123", "Vitex", "02.021 (HW 1)");
            var details = VitexReceiver.DeviceDetails(new(123, 0x21, 1, 2, 0));
            var registrations = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => store.Register(identity, details, default)));
            var device = Assert.IsType<GpsDevice>(registrations[0]);
            Assert.All(registrations, item => Assert.Equal(device, item));
            Assert.Null(device.VehicleId);
            await using (var count = source.CreateCommand("SELECT count(*) FROM module")) Assert.Equal(1L, await count.ExecuteScalarAsync());
            await using (var assign = source.CreateCommand($"INSERT INTO vehicle VALUES(42,{device.ModuleId}); UPDATE module SET imei='retained'")) await assign.ExecuteNonQueryAsync();
            var updated = await store.Register(identity, details with { FirmwareVersion = "3" }, default);
            Assert.Equal(42, updated!.VehicleId);
            await using (var read = source.CreateCommand("SELECT imei,version,manufacturer,device_name,state FROM module"))
            await using (var reader = await read.ExecuteReaderAsync())
            {
                Assert.True(await reader.ReadAsync());
                Assert.Equal("retained", reader.GetString(0)); Assert.Equal("3", reader.GetString(1));
                Assert.Equal("Vitex", reader.GetString(2)); Assert.Equal("02.021 (HW 1)", reader.GetString(3)); Assert.False(reader.GetBoolean(4));
            }
            await using (var disable = source.CreateCommand("UPDATE module SET accept_data=false")) await disable.ExecuteNonQueryAsync();
            Assert.Null(await store.Register(identity, details with { FirmwareVersion = "4" }, default));
            await using (var version = source.CreateCommand("SELECT version FROM module")) Assert.Equal("3", await version.ExecuteScalarAsync());
            await using (var duplicate = source.CreateCommand("INSERT INTO module(serial_no,state,manufacturer,device_name) VALUES ('00000123',false,'Vitex','02.021 (HW 1)')")) await duplicate.ExecuteNonQueryAsync();
            Assert.Null(await store.Register(identity, details, default));

            // Same serial can belong to different manufacturers and different device names.
            var otherMaker = await store.Register(identity with { Manufacturer = "Other" }, details with { Manufacturer = "Other" }, default);
            var otherModel = await store.Register(identity with { DeviceName = "Other model" }, details with { DeviceName = "Other model" }, default);
            Assert.NotNull(otherMaker); Assert.NotNull(otherModel);
            Assert.NotEqual(device.ModuleId, otherMaker.ModuleId); Assert.NotEqual(otherMaker.ModuleId, otherModel.ModuleId);
            var laterSerial = new GpsIdentity(IdentityKind.SerialNumber, "00000999", "Vitex", details.DeviceName);
            var beforeImei = await store.Register(laterSerial, details, default);
            var imeiIdentity = new GpsIdentity(IdentityKind.Imei, "123456789012345");
            var imeiDetails = details with { SerialNumber = laterSerial.Value, Imei = imeiIdentity.Value };
            var afterImei = await store.Register(imeiIdentity, imeiDetails, default);
            Assert.Equal(beforeImei!.ModuleId, afterImei!.ModuleId);
            var changedSerial = await store.Register(imeiIdentity, imeiDetails with { SerialNumber = "00000888", FirmwareVersion = "77" }, default);
            Assert.Equal(afterImei.ModuleId, changedSerial!.ModuleId);
            Assert.Null(await store.Resolve(laterSerial, default));
            // The full passport is primary: a replacement modem can supply a new, unclaimed IMEI.
            var replacementImei = new GpsIdentity(IdentityKind.Imei, "999999999999999");
            var replacement = await store.Register(replacementImei, imeiDetails with { SerialNumber = "00000888", Imei = replacementImei.Value }, default);
            Assert.Equal(afterImei.ModuleId, replacement!.ModuleId);
            Assert.Null(await store.Resolve(imeiIdentity, default));
            // A unique bare legacy serial keeps its original module ID.
            await using (var legacy = source.CreateCommand("INSERT INTO module(serial_no,state) VALUES ('00000777',false)")) await legacy.ExecuteNonQueryAsync();
            var qualified = await store.Register(laterSerial with { Value = "00000777" }, details, default);
            await using (var old = source.CreateCommand("SELECT id FROM module WHERE serial_no='00000777'"))
                Assert.Equal((int)(await old.ExecuteScalarAsync())!, qualified!.ModuleId);

            // A real registration frame creates a detached module and acknowledges GPS without position tables.
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
            var server = Task.Run(async () =>
            {
                using var socket = await listener.AcceptTcpClientAsync(deadline.Token);
                try { await new VitexReceiver(store).Run(socket.GetStream(), deadline.Token); }
                catch (EndOfStreamException) { }
            });
            await using (var client = await PacketConnection.ConnectTcpAsync("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port, ct: deadline.Token))
            {
                await client.SendAsync(new(1, PacketFlags.WaitAnswer, [Blocks.Registration(new(456, 0x41, 7, 8, 0)), Blocks.Digits(BlockType.Imei, "111111111111111"),
                    Blocks.Time(DateTimeOffset.UtcNow), Blocks.Navigation(new(30, 50, 10, 90, 8, 20))]), TimeSpan.FromSeconds(5), deadline.Token);
                var answer = await client.ReceiveAsync(TimeSpan.FromSeconds(5), deadline.Token);
                Assert.Equal(AuthorizationResult.Accepted, Blocks.ReadAuthorization(answer.Blocks.Single(b => b.Type == 2)));
            }
            await server.WaitAsync(deadline.Token);
            var detached = await store.Resolve(new(IdentityKind.SerialNumber, "00000456", "Vitex", "06.017E (HW 7)"), default);
            Assert.NotNull(detached); Assert.Null(detached.VehicleId);
            Assert.Equal(detached.ModuleId, (await store.Resolve(new(IdentityKind.Imei, "111111111111111"), default))!.ModuleId);
            await using (var passport = source.CreateCommand("SELECT device_name || ':' || version FROM module WHERE serial_no='00000456'"))
                Assert.Equal("06.017E (HW 7):8", await passport.ExecuteScalarAsync());
        }
        finally
        {
            await using var drop = new NpgsqlCommand("DROP DATABASE " + name + " WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }

    [ManagementDatabaseFact]
    public Task LegacySerialAdoptionPreservesVehicleForImeiAndSerialRegistrations() => WithDatabase(async source =>
    {
        await using (var setup = source.CreateCommand("""
            INSERT INTO module(id,serial_no,state) VALUES (5,'404426333',false), (15,'908092992',false);
            INSERT INTO vehicle VALUES (5,5), (21,15);
            UPDATE module SET manufacturer=' ',device_name='',imei=' ' WHERE id=15;
            """)) await setup.ExecuteNonQueryAsync();
        var store = new PostgresGpsStore(source, TimeZoneInfo.Utc);
        var details = new GpsDeviceDetails("Vitex", "Vitex Legacy (HW 0x0200)", "2.86", "404426333", "123456789012345");
        var identity = new GpsIdentity(IdentityKind.Imei, details.Imei!);
        var registrations = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => store.Register(identity, details, default)));
        Assert.All(registrations, device => Assert.Equal(new GpsDevice(identity, 5, 5), device));
        var serialIdentity = new GpsIdentity(IdentityKind.SerialNumber, "908092992", details.Manufacturer, details.DeviceName);
        var serialDetails = details with { SerialNumber = serialIdentity.Value, Imei = null };
        Assert.Equal(new GpsDevice(serialIdentity, 15, 21), await store.Register(serialIdentity, serialDetails, default));
        Assert.Equal(new GpsDevice(identity, 5, 5), await store.Resolve(identity, default));
        await using var count = source.CreateCommand("SELECT count(*) FROM module");
        Assert.Equal(2L, await count.ExecuteScalarAsync());
        await using var passport = source.CreateCommand("SELECT manufacturer || ':' || device_name || ':' || version FROM module WHERE id=5");
        Assert.Equal("Vitex:Vitex Legacy (HW 0x0200):2.86", await passport.ExecuteScalarAsync());
    });

    [ManagementDatabaseFact]
    public Task KnownPassportOrImeiTakesPrecedenceOverLegacySerialWithoutMerging() => WithDatabase(async source =>
    {
        await using (var setup = source.CreateCommand("""
            INSERT INTO module(id,serial_no,state) VALUES (5,'404426333',false);
            INSERT INTO module(id,serial_no,state,imei,manufacturer,device_name)
                VALUES (64,'404426333',false,'123456789012345','Vitex','Legacy');
            INSERT INTO vehicle VALUES (5,5);
            """)) await setup.ExecuteNonQueryAsync();
        var store = new PostgresGpsStore(source, TimeZoneInfo.Utc);
        var identity = new GpsIdentity(IdentityKind.Imei, "123456789012345");
        var details = new GpsDeviceDetails("Vitex", "Legacy", "2.86", "404426333", identity.Value);
        // Existing duplicates require the separately reviewed repair, never implicit reassignment.
        Assert.Equal(new GpsDevice(identity, 64, null), await store.Register(identity, details, default));
        await using (var change = source.CreateCommand("UPDATE module SET serial_no='different' WHERE id=64"))
            await change.ExecuteNonQueryAsync();
        Assert.Equal(new GpsDevice(identity, 64, null), await store.Register(identity, details, default));
        await using var original = source.CreateCommand("SELECT count(*) FROM module m JOIN vehicle v ON v.module_id=m.id WHERE m.id=5 AND m.manufacturer IS NULL AND v.id=5");
        Assert.Equal(1L, await original.ExecuteScalarAsync());
    });

    [ManagementDatabaseFact]
    public Task RenamingLegacyHardwareKeepsSerialOnlyModuleAndRejectsDuplicateAliases() => WithDatabase(async source =>
    {
        await using (var setup = source.CreateCommand("""
            INSERT INTO module(id,serial_no,state,manufacturer,device_name)
                VALUES (5,'404426333',false,'Vitex','Vitex Legacy (HW 0x0200)');
            INSERT INTO vehicle VALUES (5,5);
            """)) await setup.ExecuteNonQueryAsync();
        var store = new PostgresGpsStore(source, TimeZoneInfo.Utc);
        var details = new GpsDeviceDetails("Vitex", "ВРД Legacy 2.00", "2.86", "404426333")
        {
            PreviousDeviceName = "Vitex Legacy (HW 0x0200)"
        };
        var identity = new GpsIdentity(IdentityKind.SerialNumber, details.SerialNumber!, details.Manufacturer, details.DeviceName);
        Assert.Equal(new GpsDevice(identity, 5, 5), await store.Register(identity, details, default));
        Assert.Equal(new GpsDevice(identity, 5, 5), await store.Resolve(identity, default));
        await using (var check = source.CreateCommand("SELECT device_name FROM module WHERE id=5"))
            Assert.Equal("ВРД Legacy 2.00", await check.ExecuteScalarAsync());
        await using (var setup = source.CreateCommand("""
            INSERT INTO module(id,serial_no,state,manufacturer,device_name)
                VALUES (64,'404426333',false,'Vitex','Vitex Legacy (HW 0x0200)');
            """)) await setup.ExecuteNonQueryAsync();
        Assert.Null(await store.Register(identity, details, default));
        await using var count = source.CreateCommand("SELECT count(*) FROM module");
        Assert.Equal(2L, await count.ExecuteScalarAsync());
    });

    [ManagementDatabaseFact]
    public Task RegistrationRejectsAmbiguousLegacySerialAndConflictingKnownKeys() => WithDatabase(async source =>
    {
        var store = new PostgresGpsStore(source, TimeZoneInfo.Utc);
        var identity = new GpsIdentity(IdentityKind.Imei, "123456789012345");
        var details = new GpsDeviceDetails("Vitex", "Legacy", "2.86", "404426333", identity.Value);
        await using (var setup = source.CreateCommand("""
            INSERT INTO module(serial_no,state) VALUES ('404426333',false), ('404426333',false);
            """)) await setup.ExecuteNonQueryAsync();
        Assert.Null(await store.Register(identity, details, default));
        await using (var check = source.CreateCommand("SELECT count(*) FROM module WHERE manufacturer IS NULL"))
            Assert.Equal(2L, await check.ExecuteScalarAsync());
        await using (var setup = source.CreateCommand("""
            UPDATE module SET manufacturer='Vitex',device_name='Legacy' WHERE id=1;
            UPDATE module SET imei='123456789012345' WHERE id=2;
            """)) await setup.ExecuteNonQueryAsync();
        Assert.Null(await store.Register(identity, details, default));
        await using var unchanged = source.CreateCommand("SELECT imei IS NULL AND version IS NULL FROM module WHERE id=1");
        Assert.Equal(true, await unchanged.ExecuteScalarAsync());
    });

    [ManagementDatabaseFact]
    public Task LegacyAdoptionHonorsDisabledAndAmbiguousAssignmentsAndRollsBackPassport() => WithDatabase(async source =>
    {
        var store = new PostgresGpsStore(source, TimeZoneInfo.Utc);
        var identity = new GpsIdentity(IdentityKind.SerialNumber, "404426333", "Vitex", "Legacy");
        var details = new GpsDeviceDetails("Vitex", "Legacy", "2.86", identity.Value);
        await using (var setup = source.CreateCommand("INSERT INTO module(serial_no,state,accept_data) VALUES ('404426333',false,false)"))
            await setup.ExecuteNonQueryAsync();
        Assert.Null(await store.Register(identity, details, default));
        await using (var setup = source.CreateCommand("UPDATE module SET accept_data=true; INSERT INTO vehicle VALUES (5,1),(21,1)"))
            await setup.ExecuteNonQueryAsync();
        Assert.Null(await store.Register(identity, details, default));
        await using var unchanged = source.CreateCommand("SELECT count(*) FROM module WHERE manufacturer IS NULL AND device_name IS NULL AND version IS NULL");
        Assert.Equal(1L, await unchanged.ExecuteScalarAsync());
    });

    [ManagementDatabaseFact]
    public Task SerialFallbackDoesNotAdoptRowsWithAnyKnownPassportOrImei() => WithDatabase(async source =>
    {
        var store = new PostgresGpsStore(source, TimeZoneInfo.Utc);
        foreach (var column in new[] { "manufacturer", "device_name", "imei" })
        {
            await using (var setup = source.CreateCommand($"TRUNCATE module; INSERT INTO module(serial_no,state,{column}) VALUES ('404426333',false,'known')"))
                await setup.ExecuteNonQueryAsync();
            var identity = new GpsIdentity(IdentityKind.SerialNumber, "404426333", "Vitex", "Legacy");
            Assert.NotNull(await store.Register(identity, new("Vitex", "Legacy", "2.86", identity.Value), default));
            await using var count = source.CreateCommand("SELECT count(*) FROM module");
            Assert.Equal(2L, await count.ExecuteScalarAsync());
        }
    });

    private static async Task WithDatabase(Func<NpgsqlDataSource, Task> test)
    {
        var settings = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("TRACKNET_TEST_CONNECTION")) { Pooling = false };
        var name = "tracknet_registration_test_" + Guid.NewGuid().ToString("N");
        await using var admin = new NpgsqlConnection(settings.ConnectionString);
        await admin.OpenAsync();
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
}
