using Npgsql;
using TrackNet.Gps;
using Xunit;

namespace TrackNet.Api.Tests;

[Collection("Database")]
public sealed class GpsStoreTests
{
    [ManagementDatabaseFact]
    public Task MonthCreationAndPacketWritesPreserveLegacyBoundariesAndAtomicity() =>
        OtherCollectorRegistrationTests.Database(async source =>
        {
            await using (var setup = source.CreateCommand("""
                ALTER TABLE module ADD COLUMN update_time timestamp;
                ALTER TABLE vehicle
                    ADD COLUMN latest_pos_time timestamp,
                    ADD COLUMN latitude numeric, ADD COLUMN longitude numeric,
                    ADD COLUMN speed int, ADD COLUMN direction int;
                INSERT INTO module(id, serial_no, state) VALUES(12, '123', false);
                INSERT INTO vehicle(id, module_id) VALUES(34, 12);
                CREATE TABLE position (
                    time timestamp, mobile_id int, state int, latitude numeric,
                    longitude numeric, speed int, direction int, sattelits int,
                    distance int, digital_im int, digital_is int, digital_os int,
                    analog_is1 int, analog_is2 int, analog_is3 int
                );
                CREATE TABLE tracknet_gps_io (
                    mobile_id int, time timestamp, source text, payload jsonb,
                    PRIMARY KEY(mobile_id, time, source)
                );
                """))
            {
                await setup.ExecuteNonQueryAsync();
            }

            var zone = TimeZoneInfo.CreateCustomTimeZone("Test UTC+2", TimeSpan.FromHours(2), "UTC+2", "UTC+2");
            var store = new PostgresGpsStore(source, zone);
            var withoutCreation = new PostgresGpsStore(source, zone, createPartitions: false);
            var device = Assert.IsType<GpsDevice>(await store.Resolve(new(IdentityKind.SerialNumber, "123"), default));
            var telemetry = new GpsTelemetry("fixture", 1, 0, 100, [new(1, "0A")]);
            var january = new GpsRecord(new(2001, 1, 31, 21, 59, 0, TimeSpan.Zero), 50, 30, 90, 8, 20, Telemetry: telemetry);
            var february = january with { Time = january.Time.AddMinutes(2), Latitude = 50.001m };

            await Assert.ThrowsAsync<InvalidOperationException>(() => withoutCreation.Save(device, [january], default));
            Assert.Equal(0L, await Scalar(source, "SELECT count(*) FROM tracknet_gps_io"));

            await Task.WhenAll(
                store.Save(device, [february, january], default),
                store.Save(device, [january, february], default));
            Assert.Equal(2L, await Scalar(source, "SELECT count(*) FROM position"));
            Assert.Equal(0L, await Scalar(source, "SELECT count(*) FROM ONLY position"));
            Assert.Equal(new DateTime(2001, 1, 31, 23, 59, 0), await Scalar(source, "SELECT time FROM position_y2001m1"));
            Assert.Equal(new DateTime(2001, 2, 1, 0, 1, 0), await Scalar(source, "SELECT time FROM position_y2001m2"));
            Assert.Equal(2L, await Scalar(source, "SELECT count(*) FROM pg_inherits WHERE inhparent='position'::regclass"));
            Assert.Equal(2L, await Scalar(source, "SELECT count(*) FROM pg_rules WHERE tablename='position'"));
            Assert.Equal(4L, await Scalar(source, "SELECT count(*) FROM pg_indexes WHERE tablename IN ('position_y2001m1','position_y2001m2')"));

            var beforeConflict = january with { Time = january.Time.AddMinutes(-1) };
            var conflict = january with { Latitude = 51 };
            await Assert.ThrowsAsync<InvalidDataException>(() => store.Save(device, [beforeConflict, conflict], default));
            Assert.Equal(2L, await Scalar(source, "SELECT count(*) FROM position"));
            Assert.Equal(2L, await Scalar(source, "SELECT count(*) FROM tracknet_gps_io"));

            // An old packet is stored without moving the current vehicle backwards.
            await withoutCreation.Save(device, [beforeConflict], default);
            Assert.Equal(new DateTime(2001, 2, 1, 0, 1, 0), await Scalar(source, "SELECT latest_pos_time FROM vehicle WHERE id=34"));
            Assert.Equal(50.001m, await Scalar(source, "SELECT latitude FROM vehicle WHERE id=34"));

            // The compatibility rule still routes inserts made through the parent table.
            await using (var insert = source.CreateCommand("INSERT INTO position(time,mobile_id) VALUES ('2001-02-10',99)"))
            {
                await insert.ExecuteNonQueryAsync();
            }
            Assert.Equal("position_y2001m2", await Scalar(source, "SELECT tableoid::regclass::text FROM position WHERE mobile_id=99"));

            await using (var detach = source.CreateCommand("UPDATE vehicle SET module_id=NULL WHERE id=34"))
            {
                await detach.ExecuteNonQueryAsync();
            }
            await Assert.ThrowsAsync<InvalidDataException>(() => store.Save(device, [february], default));
            var detached = Assert.IsType<GpsDevice>(await store.Resolve(device.Identity, default));
            await store.Save(detached, [january with { Time = january.Time.AddMonths(2) }], default);
            Assert.Equal(2L, await Scalar(source, "SELECT count(*) FROM pg_inherits WHERE inhparent='position'::regclass"));
        });

    private static async Task<object?> Scalar(NpgsqlDataSource source, string sql)
    {
        await using var command = source.CreateCommand(sql);
        return await command.ExecuteScalarAsync();
    }
}
