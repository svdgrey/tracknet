using System.Buffers.Binary;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TrackNet.Collectors.VitexLegacy;
using TrackNet.Gps;
using TrackNet.Gps.Messaging;
using TrackNet.Data;
using TrackNet.Api.Monitoring;
using Xunit;

namespace TrackNet.Api.Tests;

[Collection("Database")]
public sealed class GpsQualityDatabaseTests
{
    private static GpsQualityOptions CorrectTime()
    {
        var options = GpsQualityTests.RectangleOnly();
        options.FuturePolicy = FutureGpsPolicy.ServerTime;
        return options;
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = GpsQualityTests.Now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [ManagementDatabaseFact]
    public Task DefaultDiscardsFuturePointsButAcknowledgesAndAcceptsTheNextPacket() =>
        OtherCollectorRegistrationTests.Database(async source =>
        {
            await Setup(source);
            await new PostgresDeviceMessageStore(source).Initialize(default);
            var store = new PostgresGpsStore(source, TimeZoneInfo.Utc, messagingProtocol: "vitex-legacy",
                timeProvider: new Clock());
            var session = new LegacySession(store, new());
            var payload = Convert.FromHexString(GpsQualityTests.ProductionFrame)[5..^2];
            BinaryPrimitives.WriteUInt32BigEndian(payload, 123);
            await OtherCollectorRegistrationTests.Exchange(session.Run, async (stream, ct) =>
            {
                await stream.WriteAsync(VitexLegacyTests.ConfigurationFrame(), ct);
                await stream.WriteAsync(LegacyPacket.Frame(150, 0x12, payload), ct);
                var ack = new byte[12];
                await stream.ReadExactlyAsync(ack, ct);
                Assert.Equal(LegacyPacket.Frame(150, 0, new byte[5]), ack);
                foreach (var table in new[] { "position", "tracknet_gps_io", "tracknet_device_inbox" })
                    Assert.Equal(0L, await Scalar(source, $"SELECT count(*) FROM {table}"));
                Assert.Equal(DBNull.Value, await Scalar(source, "SELECT latest_pos_time FROM vehicle WHERE id=34"));
                await stream.WriteAsync(Convert.FromHexString((string)VitexLegacyTests.Vectors.Last()[0]), ct);
                await stream.ReadExactlyAsync(ack, ct);
                Assert.Equal(LegacyPacket.Frame(128, 0, new byte[5]), ack);
                Assert.Equal(1L, await Scalar(source, "SELECT count(*) FROM position"));
            });
        });

    [ManagementDatabaseFact]
    public Task MixedBatchFiltersPerPointAndCorrectionRetainsOriginalTimeAndFix() =>
        OtherCollectorRegistrationTests.Database(async source =>
        {
            await Setup(source);
            var now = GpsQualityTests.Now;
            var store = new PostgresGpsStore(source, TimeZoneInfo.Utc, timeProvider: new Clock());
            var device = (await store.Resolve(new(IdentityKind.SerialNumber, "123"), default))!;
            var current = new GpsRecord(now, 50.45m, 30.52m, 90, 12, 40, 12);
            var future = current with { Time = now.AddDays(1), Speed = 33 };
            Assert.Equal(2, await store.SaveWithCount(device,
                [future, current, current with { Time = now.AddMinutes(-1) }], default));
            Assert.Equal(2L, await Scalar(source, "SELECT count(*) FROM position"));
            var correcting = new PostgresGpsStore(source, TimeZoneInfo.Utc,
                qualityOptions: CorrectTime(), timeProvider: new Clock());
            await correcting.Save(device, [future, future with { Time = now.AddSeconds(61) }], default);
            Assert.Equal(4L, await Scalar(source, "SELECT count(DISTINCT time) FROM position"));
            Assert.Equal(2L, await Scalar(source, """
                SELECT count(*) FROM position WHERE latitude=50.45 AND speed=33 AND distance=12
                AND time BETWEEN '2026-12-10 07:28:53' AND '2026-12-10 07:28:53.000002'
                """));
            Assert.Equal(2L, await Scalar(source, """
                SELECT count(DISTINCT payload->'GpsQuality'->>'DeviceTime') FROM tracknet_gps_io
                WHERE payload->'GpsQuality'->>'CoordinatesValid'='true'
                """));
        });

    [ManagementDatabaseFact]
    public Task SpoofedLegacyPacketsAreCommittedBeforeAckAndKeepSeparatePeripheralEvents() =>
        OtherCollectorRegistrationTests.Database(async source =>
        {
            await Setup(source);
            await new PostgresDeviceMessageStore(source).Initialize(default);
            var clock = new Clock();
            var store = new PostgresGpsStore(source, TimeZoneInfo.Utc, messagingProtocol: "vitex-legacy",
                qualityOptions: CorrectTime(), timeProvider: clock);
            var session = new LegacySession(store, new());
            var payload = Convert.FromHexString(GpsQualityTests.ProductionFrame)[5..^2];
            BinaryPrimitives.WriteUInt32BigEndian(payload, 123);
            var originalInput = payload[4 + 26];

            await OtherCollectorRegistrationTests.Exchange(session.Run, async (stream, ct) =>
            {
                await stream.WriteAsync(VitexLegacyTests.ConfigurationFrame(), ct);
                for (byte i = 0; i < 3; i++)
                {
                    // A -> B -> A with a frozen GPS clock are three distinct events.
                    payload[4 + 26] = i == 1 ? (byte)(originalInput ^ 1) : originalInput;
                    await stream.WriteAsync(LegacyPacket.Frame((byte)(150 + i), 0x12, payload), ct);
                    var ack = new byte[12];
                    await stream.ReadExactlyAsync(ack, ct);
                    Assert.Equal(LegacyPacket.Frame((byte)(150 + i), 0, new byte[5]), ack);
                    Assert.Equal(0L, await Scalar(source, "SELECT count(*) FROM position"));
                    Assert.Equal((long)i + 1, await Scalar(source, "SELECT count(*) FROM tracknet_device_inbox"));
                }
                // The same socket must still accept a normal GPS packet.
                var good = Convert.FromHexString((string)VitexLegacyTests.Vectors.Last()[0]);
                await stream.WriteAsync(good, ct);
                var lastAck = new byte[12];
                await stream.ReadExactlyAsync(lastAck, ct);
                Assert.Equal(LegacyPacket.Frame(128, 0, new byte[5]), lastAck);
            });

            Assert.Equal(1L, await Scalar(source, "SELECT count(*) FROM position"));
            Assert.Equal(3L, await Scalar(source, "SELECT count(DISTINCT time) FROM tracknet_gps_io WHERE payload ? 'GpsQuality'"));
            Assert.Equal(3L, await Scalar(source, """
                SELECT count(*) FROM tracknet_gps_io WHERE payload->'GpsQuality'->>'CoordinatesValid'='false'
                  AND (payload->'GpsQuality'->>'Speed')::int=210
                  AND payload->'GpsQuality'->'Reasons' ? 'outside-habitat'
                  AND payload->'GpsQuality'->'Reasons' ? 'device-time'
                  AND payload->'GpsQuality'->>'DeviceTime' LIKE '2028-%'
                """));
            Assert.Equal(GpsQualityTests.Now.UtcDateTime.AddTicks(30).Ticks,
                ((DateTime)(await Scalar(source, "SELECT max(time) FROM tracknet_gps_io"))!).Ticks);
            // Only the valid packet contributes to the map.
            Assert.Equal(50.5m, await Scalar(source, "SELECT latitude FROM vehicle WHERE id=34"));
            Assert.Equal(40, await Scalar(source, "SELECT speed FROM vehicle WHERE id=34"));
            Assert.Equal(0L, await Scalar(source, "SELECT count(*) FROM pg_class WHERE relname LIKE 'position_y2028%'"));

            var reader = new PositionReader(source);
            var day = DateTime.SpecifyKind(GpsQualityTests.Now.Date, DateTimeKind.Unspecified);
            var history = await reader.ReadHistoryAsync(34, day, day.AddDays(1));
            Assert.Empty(history.Points);

            var device = (await store.Resolve(new(IdentityKind.SerialNumber, "123"), default))!;
            var valid = new GpsRecord(GpsQualityTests.Now.AddMinutes(1), 50.45m, 30.52m, 90, 12, 40, 90000);
            clock.Now = valid.Time;
            await store.Save(device, [valid], default);
            await store.Save(device, [valid], default); // Exact retransmission still succeeds.
            var withFix = await reader.ReadHistoryAsync(34, day, day.AddDays(1));
            Assert.Single(withFix.Points);
            Assert.Equal(90000, withFix.Points[^1].Distance);
        });

    [ManagementDatabaseFact]
    public Task PostFilterKeepsOnlyValidPositionsAndPreservesIoBetweenFixes() =>
        OtherCollectorRegistrationTests.Database(async source =>
        {
            await Setup(source);
            var store = new PostgresGpsStore(source, TimeZoneInfo.Utc, timeProvider: new Clock(),
                qualityOptions: new() { UkraineOnly = true });
            var device = (await store.Resolve(new(IdentityKind.SerialNumber, "123"), default))!;
            var p = new GpsRecord(GpsQualityTests.Now.AddMinutes(-2), 50.45m, 30.52m, 361, 8, 38, 209);
            Assert.Equal(2, await store.SaveWithCount(device, [
                p, p with { Satellites = 0 }, p with { Speed = null }, p with { DistanceMeters = -1 },
                p with { Latitude = 47, Longitude = 28.83m }, p with { Time = p.Time.AddSeconds(20) }
            ], default));
            Assert.Equal(4L, await Scalar(source, "SELECT count(*) FROM tracknet_gps_io"));
            Assert.Equal(2L, await Scalar(source, "SELECT count(*) FROM position WHERE direction=1"));
            var day = DateTime.SpecifyKind(GpsQualityTests.Now.Date, DateTimeKind.Unspecified);
            var history = await new PositionReader(source).ReadHistoryAsync(34, day, day.AddDays(1));
            Assert.Equal(2, Assert.Single(HistoryReader.Analyze(history.Points).Tracks).Length);
            Assert.Equal(209, history.Points[1].Distance);
        });

    [ManagementDatabaseFact]
    public Task MapRetainsMovingCourseWhileStoppedButHistoryKeepsReportedCourse() =>
        OtherCollectorRegistrationTests.Database(async source =>
        {
            await Setup(source);
            var store = new PostgresGpsStore(source, TimeZoneInfo.Utc, timeProvider: new Clock());
            var device = (await store.Resolve(new(IdentityKind.SerialNumber, "123"), default))!;
            var point = new GpsRecord(GpsQualityTests.Now.AddMinutes(-1), 50.45m, 30.52m, 90, 12, 20);
            await store.Save(device, [point], default);
            foreach (int? speed in new[] { 0, 4, 5 })
            {
                point = point with { Time = point.Time.AddSeconds(5), Speed = speed, Direction = point.Direction + 45 };
                await store.Save(device, [point], default);
                Assert.Equal(speed == 5 ? point.Direction : 90, await Scalar(source, "SELECT direction FROM vehicle WHERE id=34"));
                Assert.Equal(point.Direction, await Scalar(source, "SELECT direction FROM position ORDER BY time DESC LIMIT 1"));
            }
        });

    [ManagementDatabaseFact]
    public Task InvalidGpsRetainsMapLocationButNotSpeedOrDistanceAcrossTheGap() =>
        OtherCollectorRegistrationTests.Database(async source =>
        {
            await Setup(source);
            var clock = new Clock();
            var store = new PostgresGpsStore(source, TimeZoneInfo.Utc,
                qualityOptions: CorrectTime(), timeProvider: clock);
            var device = (await store.Resolve(new(IdentityKind.SerialNumber, "123"), default))!;
            var valid = new GpsRecord(GpsQualityTests.Now.AddMinutes(-2), 50.45m, 30.52m, 90, 12, 40, null);
            await store.Save(device, [valid], default);
            var raw = LegacyPacket.Decode(Convert.FromHexString(GpsQualityTests.ProductionFrame).AsSpan(3)).Position();
            await store.Save(device, [raw, raw], default);
            Assert.Equal(50.45m, await Scalar(source, "SELECT latitude FROM vehicle WHERE id=34"));
            Assert.Equal(30.52m, await Scalar(source, "SELECT longitude FROM vehicle WHERE id=34"));
            Assert.Equal(90, await Scalar(source, "SELECT direction FROM vehicle WHERE id=34"));
            Assert.Equal(DBNull.Value, await Scalar(source, "SELECT speed FROM vehicle WHERE id=34"));
            Assert.Equal(valid.Time.UtcDateTime.Ticks,
                ((DateTime)(await Scalar(source, "SELECT latest_pos_time FROM vehicle WHERE id=34"))!).Ticks);
            Assert.Equal(0L, await Scalar(source, "SELECT count(*) FROM position WHERE latitude IS NULL AND speed IS NULL AND distance=0"));

            // An older archive must not replace the retained location.
            await store.Save(device, [valid with { Time = valid.Time.AddMinutes(-1), Latitude = 49 }], default);
            Assert.Equal(50.45m, await Scalar(source, "SELECT latitude FROM vehicle WHERE id=34"));

            // A no-fix packet also retains the map, but does not assert that the car stopped.
            clock.Now = GpsQualityTests.Now.AddMinutes(2);
            await store.Save(device, [valid with { Time = GpsQualityTests.Now.AddSeconds(30), Satellites = 0 }], default);
            Assert.Equal(50.45m, await Scalar(source, "SELECT latitude FROM vehicle WHERE id=34"));
            Assert.Equal(DBNull.Value, await Scalar(source, "SELECT speed FROM vehicle WHERE id=34"));

            // Do not calculate a straight-line distance from the retained (stale) point.
            await store.Save(device, [valid with { Time = GpsQualityTests.Now.AddMinutes(1), Latitude = 50.46m }], default);
            Assert.Equal(50.46m, await Scalar(source, "SELECT latitude FROM vehicle WHERE id=34"));
            Assert.Equal(40, await Scalar(source, "SELECT speed FROM vehicle WHERE id=34"));
            Assert.Equal(0, await Scalar(source, "SELECT distance FROM position ORDER BY time DESC LIMIT 1"));
            await store.Save(device, [valid with { Time = GpsQualityTests.Now.AddMinutes(2), Latitude = 50.47m }], default);
            Assert.True((int)(await Scalar(source, "SELECT distance FROM position ORDER BY time DESC LIMIT 1"))! > 1000);
        });

    [ManagementDatabaseFact]
    public Task MissingMapLocationRecoversOnlyFromUsableHistory() =>
        OtherCollectorRegistrationTests.Database(async source =>
        {
            await Setup(source);
            var store = new PostgresGpsStore(source, TimeZoneInfo.Utc,
                qualityOptions: CorrectTime(), timeProvider: new Clock());
            var device = (await store.Resolve(new(IdentityKind.SerialNumber, "123"), default))!;
            var raw = LegacyPacket.Decode(Convert.FromHexString(GpsQualityTests.ProductionFrame).AsSpan(3)).Position();
            await store.Save(device, [raw], default);
            Assert.Equal(DBNull.Value, await Scalar(source, "SELECT latitude FROM vehicle WHERE id=34"));

            await using var seed = source.CreateCommand("""
                INSERT INTO position(time,mobile_id,latitude,longitude,speed,direction,sattelits,distance) VALUES
                  ('2026-12-01',34,50.4,30.5,20,45,8,0),
                  ('2026-12-02',34,50.5,30.6,20,90,8,0),
                  ('2026-12-03',34,12,77,210,90,8,0),
                  ('2026-12-04',34,50.6,30.7,20,90,0,0),
                  ('2028-12-01',34,50.7,30.8,20,90,8,0);
                """);
            await seed.ExecuteNonQueryAsync();
            await store.Save(device, [raw], default);
            Assert.Equal(50.5m, await Scalar(source, "SELECT latitude FROM vehicle WHERE id=34"));
            Assert.Equal(30.6m, await Scalar(source, "SELECT longitude FROM vehicle WHERE id=34"));
            Assert.Equal(DBNull.Value, await Scalar(source, "SELECT speed FROM vehicle WHERE id=34"));

            // A spoofed cached point from an older collector is repaired too.
            await using var clear = source.CreateCommand("UPDATE vehicle SET latitude=12, longitude=77 WHERE id=34");
            await clear.ExecuteNonQueryAsync();
            await store.Save(device, [raw], default);
            Assert.Equal(50.5m, await Scalar(source, "SELECT latitude FROM vehicle WHERE id=34"));
        });

    [ManagementDatabaseFact]
    public Task InvalidGpsAndIoRollBackTogetherOnStorageFailure() =>
        OtherCollectorRegistrationTests.Database(async source =>
        {
            await Setup(source);
            var store = new PostgresGpsStore(source, TimeZoneInfo.Utc, qualityOptions: CorrectTime(), timeProvider: new Clock());
            var device = (await store.Resolve(new(IdentityKind.SerialNumber, "123"), default))!;
            var raw = LegacyPacket.Decode(Convert.FromHexString(GpsQualityTests.ProductionFrame).AsSpan(3)).Position();
            // This constraint simulates a failure during IO storage, before commit.
            await using var alter = source.CreateCommand("ALTER TABLE tracknet_gps_io ADD CONSTRAINT test_fail CHECK (mobile_id <> 34)");
            await alter.ExecuteNonQueryAsync();
            await Assert.ThrowsAsync<PostgresException>(() => store.Save(device, [raw], default));
            Assert.Equal(0L, await Scalar(source, "SELECT count(*) FROM position"));
            Assert.Equal(0L, await Scalar(source, "SELECT count(*) FROM tracknet_gps_io"));
        });

    [ManagementDatabaseFact]
    public Task AntiSpoofSurvivesRetriesRestartAndResumesWithZeroDistance() =>
        OtherCollectorRegistrationTests.Database(async source =>
        {
            await Setup(source);
            PostgresGpsStore Open() => new(source, TimeZoneInfo.Utc, timeProvider: new Clock());
            var store = Open();
            var device = (await store.Resolve(new(IdentityKind.SerialNumber, "123"), default))!;
            var first = new GpsRecord(GpsQualityTests.Now.AddMinutes(-2), 50.45m, 30.52m, 10, 8, 0, 12);
            var jump = first with { Time = first.Time.AddSeconds(1), Latitude = 50.60m,
                Telemetry = new("vitex-legacy", 0, 0, 0, [new(0,"DEADBEEF")]),
                LegacyInputs = new(0,0,0,0,0,12,0) };
            var fast = jump with { Time = first.Time.AddSeconds(2), Latitude = 50.60225m,
                Telemetry = new("teltonika", 1, 0, 0, [new(1,"AB")]) };
            Assert.Equal(1, await store.SaveWithCount(device, [jump, first], default));
            Assert.Equal(0, await store.SaveWithCount(device, [jump, fast], default));
            await using var db = new TrackNetDbContext(new DbContextOptionsBuilder<TrackNetDbContext>().UseNpgsql(source).Options);
            var alerts = await MonitoringReader.ActiveAntiSpoof(db, [34], default);
            Assert.Equal(new AntiSpoofStatus(jump.Time.DateTime, 2), alerts[34]);
            Assert.Empty(await MonitoringReader.ActiveAntiSpoof(db, [35], default));
            Assert.Equal(50.45m, await Scalar(source, "SELECT latitude FROM vehicle WHERE id=34"));
            Assert.Equal(DBNull.Value, await Scalar(source, "SELECT speed FROM vehicle WHERE id=34"));
            Assert.Equal(1L, await Scalar(source, "SELECT count(*) FROM module WHERE update_time IS NOT NULL"));
            Assert.Equal(1L, await Scalar(source, "SELECT count(*) FROM tracknet_gps_io WHERE source='teltonika'"));
            Assert.Equal(0L, await Scalar(source, "SELECT count(*) FROM tracknet_gps_io WHERE payload::text LIKE '%DEADBEEF%'"));
            store = Open();
            var recovery = Enumerable.Range(3, 5).Select(i => first with { Time = first.Time.AddSeconds(i) }).ToArray();
            Assert.Equal(0, await store.SaveWithCount(device, recovery[..4], default));
            Assert.Equal(6, (await MonitoringReader.ActiveAntiSpoof(db, [34], default))[34].RejectedCount);
            Assert.Equal(1, await store.SaveWithCount(device, [recovery[^1]], default));
            Assert.Equal(1, await store.SaveWithCount(device, [jump, fast, .. recovery], default));
            Assert.Empty(await MonitoringReader.ActiveAntiSpoof(db, [34], default));
            var next = jump with {Time = first.Time.AddSeconds(8)};
            Assert.Equal(0, await store.SaveWithCount(device, [next], default));
            Assert.Equal(new AntiSpoofStatus(next.Time.DateTime, 1), (await MonitoringReader.ActiveAntiSpoof(db, [34], default))[34]);
            var day = first.Time.Date;
            var page = await new PositionReader(source).ReadHistoryAsync(34, day, day.AddDays(1));
            Assert.Equal(2, page.Points.Count);
            Assert.Equal(0, page.Points[1].Distance);
            Assert.Equal(2, HistoryReader.Analyze(page.Points).Tracks.Length);
        });

    [ManagementDatabaseFact]
    public Task AntiSpoofCanBeDisabledWithoutDisablingGpsQuality() =>
        OtherCollectorRegistrationTests.Database(async source =>
        {
            await Setup(source);
            var store = new PostgresGpsStore(source, TimeZoneInfo.Utc, timeProvider: new Clock(),
                qualityOptions: new() { AntiSpoofEnabled = false });
            var device = (await store.Resolve(new(IdentityKind.SerialNumber, "123"), default))!;
            var first = new GpsRecord(GpsQualityTests.Now.AddMinutes(-2), 50.45m, 30.52m, 10, 8, 0);
            Assert.Equal(2, await store.SaveWithCount(device, [first,
                first with { Time = first.Time.AddSeconds(1), Latitude = 50.6m },
                first with { Time = first.Time.AddSeconds(2), Satellites = 0 }], default));
            Assert.Equal(2L, await Scalar(source, "SELECT count(*) FROM position"));
            Assert.Equal(0L, await Scalar(source, "SELECT count(*) FROM tracknet_gps_io WHERE source='gps-antispoof'"));
        });

    [ManagementDatabaseFact]
    public Task AntiSpoofRollbackDoesNotAdvanceFilter() =>
        OtherCollectorRegistrationTests.Database(async source =>
        {
            await Setup(source);
            var store = new PostgresGpsStore(source, TimeZoneInfo.Utc, timeProvider: new Clock());
            var device = (await store.Resolve(new(IdentityKind.SerialNumber, "123"), default))!;
            var first = new GpsRecord(GpsQualityTests.Now.AddMinutes(-2), 50.45m, 30.52m, 10, 8, 0);
            await store.Save(device, [first, first with { Time = first.Time.AddSeconds(1), Latitude = 50.6m }], default);
            var recovery = Enumerable.Range(2, 5).Select(i => first with { Time = first.Time.AddSeconds(i) }).ToArray();
            var conflict = recovery[^1] with { Direction = 20 };
            await Assert.ThrowsAsync<InvalidDataException>(() => store.Save(device, [.. recovery, conflict], default));
            Assert.Equal(0, await store.SaveWithCount(device, recovery[..4], default));
            Assert.Equal(1L, await Scalar(source, "SELECT count(*) FROM position"));
        });

    [ManagementDatabaseFact]
    public Task ReceptionReportsActualReasonsAndRecoversAfterFreshFix() =>
        OtherCollectorRegistrationTests.Database(async source =>
        {
            await Setup(source);
            var clock = new Clock();
            var reception = new GpsReception(clock);
            reception.Configure(30, 120);
            var store = new PostgresGpsStore(source, TimeZoneInfo.Utc, timeProvider: clock);
            var device = (await store.Resolve(new(IdentityKind.SerialNumber, "123"), default))!;
            var fix = new GpsRecord(clock.Now, 50.45m, 30.52m, 90, 5, 3, 10);
            await store.SaveWithCount(device, [fix with { Time = clock.Now.AddDays(1) }], default, reception);
            Assert.Contains("future-time", reception.Snapshot()!.Reasons);
            await store.SaveWithCount(device, [fix with { Time = clock.Now.AddDays(-1), Satellites = 0 }], default, reception);
            var invalid = reception.Snapshot()!;
            Assert.Equal("invalid", invalid.Code);
            Assert.Contains("satellites", invalid.Reasons);
            Assert.Equal(1, invalid.ArchiveDays);
            await store.SaveWithCount(device, [fix], default, reception);
            Assert.Null(reception.Snapshot());
            clock.Now = clock.Now.AddSeconds(41);
            Assert.Equal("missing", reception.Snapshot()!.Code);
            await store.SaveWithCount(device, [fix], default, reception);
            Assert.Equal("stale", reception.Snapshot()!.Code);
        });

    private static async Task Setup(NpgsqlDataSource source)
    {
        await using var command = source.CreateCommand("""
            ALTER TABLE module ADD COLUMN update_time timestamp;
            ALTER TABLE vehicle ADD COLUMN latest_pos_time timestamp,
                ADD COLUMN latitude numeric, ADD COLUMN longitude numeric,
                ADD COLUMN speed int, ADD COLUMN direction int;
            INSERT INTO module(id,serial_no,state) VALUES(12,'123',false);
            INSERT INTO vehicle(id,module_id) VALUES(34,12);
            CREATE TABLE position(time timestamp, mobile_id int, state int, latitude numeric, longitude numeric,
                speed int, direction int, sattelits int, distance int, digital_im int, digital_is int,
                digital_os int, analog_is1 int, analog_is2 int, analog_is3 int);
            CREATE TABLE tracknet_gps_io(mobile_id int, time timestamp, source text, payload jsonb,
                PRIMARY KEY(mobile_id,time,source));
            """);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<object?> Scalar(NpgsqlDataSource source, string sql)
    {
        await using var command = source.CreateCommand(sql);
        return await command.ExecuteScalarAsync();
    }
}
