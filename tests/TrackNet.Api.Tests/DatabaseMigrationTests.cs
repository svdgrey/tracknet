using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using TrackNet.Data.Migrations;
using Xunit;

namespace TrackNet.Api.Tests;

[Collection("Database")]
public sealed class DatabaseMigrationTests
{
    [Fact]
    public void CatalogContainsOnlyExplicitAdditiveScriptsWithStableChecksums()
    {
        Assert.Equal(Enumerable.Range(1, 10), DatabaseMigrations.All.Select(m => m.Version));
        foreach (var migration in DatabaseMigrations.All)
        {
            Assert.DoesNotMatch(@"(?im)^\s*(DELETE|UPDATE|DROP|TRUNCATE|BEGIN|COMMIT)\b", migration.Sql);
            Assert.Equal(64, migration.Checksum.Length);
            Assert.Equal(migration.Checksum, (migration with { Sql = migration.Sql.Replace("\r\n", "\n").Replace("\n", "\r\n") }).Checksum);
        }
    }

    [ManagementDatabaseFact]
    public Task OldDatabaseIsUpgradedConcurrentlyWithoutChangingHistoryOrAssignments() => OtherCollectorRegistrationTests.Database(async source =>
    {
        await Execute(source, """
            ALTER TABLE module DROP COLUMN manufacturer, DROP COLUMN device_name, DROP COLUMN accept_data;
            INSERT INTO module(id,serial_no,state) VALUES(5,'404426333',true);
            INSERT INTO vehicle(id,module_id) VALUES(5,5);
            CREATE TABLE position(time timestamp NOT NULL,mobile_id integer NOT NULL,latitude numeric);
            CREATE TABLE position_y2025m12(CHECK(time >= '2025-12-01' AND time < '2026-01-01')) INHERITS(position);
            CREATE UNIQUE INDEX old_position_key ON position_y2025m12(time,mobile_id);
            CREATE RULE old_month_insert AS ON INSERT TO position
                WHERE NEW.time >= '2025-12-01' AND NEW.time < '2026-01-01'
                DO INSTEAD INSERT INTO position_y2025m12 VALUES(NEW.*);
            CREATE FUNCTION public.old_partition_function() RETURNS integer LANGUAGE sql AS 'SELECT 42';
            INSERT INTO position VALUES('2025-12-15',5,50.5);
            """);
        var rule = await Scalar(source, "SELECT pg_get_ruledef(oid) FROM pg_rewrite WHERE rulename='old_month_insert'");
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => new DatabaseMigrator(source).ApplyAsync()));
        Assert.All(results, version => Assert.Equal(10, version));
        Assert.Equal(10L, await Scalar(source, "SELECT count(*) FROM tracknet_schema_migration"));
        Assert.Equal("404426333", await Scalar(source, "SELECT serial_no FROM module WHERE id=5"));
        Assert.Equal(true, await Scalar(source, "SELECT accept_data FROM module WHERE id=5"));
        Assert.Equal(5, await Scalar(source, "SELECT module_id FROM vehicle WHERE id=5"));
        Assert.Equal(50.5m, await Scalar(source, "SELECT latitude FROM position"));
        Assert.Equal(1L, await Scalar(source, "SELECT count(*) FROM pg_inherits WHERE inhparent='position'::regclass"));
        Assert.Equal(rule, await Scalar(source, "SELECT pg_get_ruledef(oid) FROM pg_rewrite WHERE rulename='old_month_insert'"));
        Assert.Equal(42, await Scalar(source, "SELECT public.old_partition_function()"));
        Assert.Equal("old_position_key", await Scalar(source, "SELECT to_regclass('old_position_key')::text"));
        await Execute(source, "INSERT INTO position VALUES('2025-12-16',5,50.6)");
        Assert.Equal(2L, await Scalar(source, "SELECT count(*) FROM position_y2025m12"));
        var history = await Scalar(source, "SELECT jsonb_agg(to_jsonb(m) ORDER BY version)::text FROM tracknet_schema_migration m");
        await using var restarted = NpgsqlDataSource.Create(OtherCollectorRegistrationTests.ConnectionString(source));
        await new DatabaseMigrator(restarted).ApplyAsync();
        Assert.Equal(history, await Scalar(source, "SELECT jsonb_agg(to_jsonb(m) ORDER BY version)::text FROM tracknet_schema_migration m"));
    });

    [ManagementDatabaseFact]
    public Task ManualSchemaAndExistingDataAreAdoptedWithoutOverwritingThem() => OtherCollectorRegistrationTests.Database(async source =>
    {
        await Execute(source, "INSERT INTO module(id,serial_no,state,accept_data,manufacturer,device_name) VALUES(5,'123',false,false,'Vitex','Existing')");
        foreach (var migration in DatabaseMigrations.All) await Execute(source, migration.Sql);
        await Execute(source, """
            INSERT INTO tracknet_gps_io VALUES(5,'2026-12-10','legacy','{"sensor":123}');
            INSERT INTO tracknet_fuel_calibration VALUES(5,5,'00000000-0000-0000-0000-000000000001','[]');
            INSERT INTO tracknet_auth_session(key_hash,ticket,expires_at) VALUES('keep',decode('1234','hex'),now()+interval '1 hour');
            INSERT INTO tracknet_data_protection_key(friendly_name,xml) VALUES('keep','existing-key');
            INSERT INTO tracknet_device_outbox(id,device_id,payload,state,expires_at)
                VALUES('00000000-0000-0000-0000-000000000001','device','{}','Queued',now()+interval '1 hour');
            INSERT INTO report_job(id,owner_id,request,fingerprint,total) VALUES('00000000-0000-0000-0000-000000000001',5,'{}','keep',1);
            """);
        await new DatabaseMigrator(source).ApplyAsync();
        Assert.Equal(false, await Scalar(source, "SELECT accept_data FROM module WHERE id=5"));
        Assert.Equal("Vitex:Existing", await Scalar(source, "SELECT manufacturer||':'||device_name FROM module WHERE id=5"));
        Assert.Equal("123", await Scalar(source, "SELECT payload->>'sensor' FROM tracknet_gps_io"));
        Assert.Equal(1L, await Scalar(source, "SELECT count(*) FROM tracknet_fuel_calibration"));
        Assert.Equal("1234", await Scalar(source, "SELECT encode(ticket,'hex') FROM tracknet_auth_session"));
        Assert.Equal("existing-key", await Scalar(source, "SELECT xml FROM tracknet_data_protection_key"));
        Assert.Equal("Queued", await Scalar(source, "SELECT state FROM tracknet_device_outbox"));
        Assert.Equal("keep", await Scalar(source, "SELECT fingerprint FROM report_job"));
        Assert.Equal(10L, await Scalar(source, "SELECT count(*) FROM tracknet_schema_migration"));
    });

    [ManagementDatabaseFact]
    public Task FailedMigrationRollsBackAndCanBeRetriedButAppliedChecksumsCannotChange() => OtherCollectorRegistrationTests.Database(async source =>
    {
        var migrator = new DatabaseMigrator(source);
        await migrator.ApplyAsync();
        var bad = new DatabaseMigration(DatabaseMigrations.CurrentVersion + 1,"test-upgrade","CREATE TABLE public.test_upgrade(id integer); SELECT 1/0;");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => migrator.ApplyAsync([.. DatabaseMigrations.All, bad]));
        Assert.Contains($"migration {bad.Version}", error.Message);
        Assert.Equal(true, await Scalar(source, "SELECT to_regclass('public.test_upgrade') IS NULL"));
        Assert.Equal(10, await Scalar(source, "SELECT max(version) FROM tracknet_schema_migration"));
        var changed = DatabaseMigrations.All.ToArray();
        changed[0] = changed[0] with { Sql = changed[0].Sql + "\nSELECT 1;" };
        Assert.Contains("checksum", (await Assert.ThrowsAsync<InvalidOperationException>(() => migrator.ApplyAsync(changed))).Message);
        await migrator.ApplyAsync([.. DatabaseMigrations.All, bad with { Sql="CREATE TABLE public.test_upgrade(id integer);" }]);
        Assert.Equal(bad.Version, await Scalar(source, "SELECT max(version) FROM tracknet_schema_migration"));
        Assert.Contains("newer", (await Assert.ThrowsAsync<InvalidOperationException>(() => migrator.ApplyAsync())).Message);
    });

    [ManagementDatabaseFact]
    public Task IncompatibleManualTableRollsBackBootstrapWithoutTouchingData() => OtherCollectorRegistrationTests.Database(async source =>
    {
        await Execute(source, """
            ALTER TABLE module DROP COLUMN manufacturer;
            CREATE TABLE tracknet_gps_io(mobile_id integer,time timestamp,source text,payload text);
            INSERT INTO tracknet_gps_io VALUES(5,'2026-12-10','old','preserve-me');
            """);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => new DatabaseMigrator(source).ApplyAsync());
        Assert.Contains("tracknet_gps_io.payload", error.Message);
        Assert.Equal("preserve-me", await Scalar(source, "SELECT payload FROM tracknet_gps_io"));
        Assert.Equal(true, await Scalar(source, "SELECT to_regclass('tracknet_schema_migration') IS NULL"));
        Assert.Equal(0L, await Scalar(source, "SELECT count(*) FROM information_schema.columns WHERE table_schema='public' AND table_name='module' AND column_name='manufacturer'"));
    });

    [ManagementDatabaseFact]
    public Task CancellationWhileWaitingForAnotherServiceDoesNotApplyAnything() => OtherCollectorRegistrationTests.Database(async source =>
    {
        await using (var connection = await source.OpenConnectionAsync())
        await using (var transaction = await connection.BeginTransactionAsync())
        {
            await using var command = new NpgsqlCommand("SELECT pg_advisory_xact_lock(732820,1)",connection,transaction);
            await command.ExecuteNonQueryAsync();
            using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new DatabaseMigrator(source).ApplyAsync(cancel.Token));
            Assert.Equal(true, await Scalar(source, "SELECT to_regclass('tracknet_schema_migration') IS NULL"));
        }
        Assert.Equal(10, await new DatabaseMigrator(source).ApplyAsync());
    });

    [ManagementDatabaseFact]
    public Task StartupWaitsForMigrationsAndNeverStartsListenersOnFailure() => OtherCollectorRegistrationTests.Database(async source =>
    {
        var builder = Host.CreateApplicationBuilder();
        var probe = new ListenerProbe(source);
        builder.Services.Configure<HostOptions>(options => options.ServicesStartConcurrently = true);
        builder.Services.AddSingleton<IHostedService>(probe); // Deliberately before migrations.
        builder.Services.AddTrackNetMigrations(_ => source);
        using (var host = builder.Build())
        {
            await host.StartAsync();
            Assert.True(probe.Started);
            await host.StopAsync();
        }
        await Execute(source, "UPDATE tracknet_schema_migration SET checksum='wrong' WHERE version=1");
        var failed = Host.CreateApplicationBuilder();
        var neverStarted = new ListenerProbe(source);
        failed.Services.AddSingleton<IHostedService>(neverStarted);
        failed.Services.AddTrackNetMigrations(_ => source);
        using var failedHost = failed.Build();
        await Assert.ThrowsAsync<InvalidOperationException>(() => failedHost.StartAsync());
        Assert.False(neverStarted.Started);
    });

    private sealed class ListenerProbe(NpgsqlDataSource source) : IHostedService
    {
        public bool Started { get; private set; }
        public async Task StartAsync(CancellationToken ct)
        {
            Assert.Equal(DatabaseMigrations.CurrentVersion, await Scalar(source, "SELECT max(version) FROM tracknet_schema_migration"));
            Started = true;
        }
        public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
    }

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
}
