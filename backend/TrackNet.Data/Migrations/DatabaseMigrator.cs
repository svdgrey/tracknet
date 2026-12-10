using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace TrackNet.Data.Migrations;

/// <summary>Transactional, additive upgrades of an existing TrackNet database.</summary>
public sealed class DatabaseMigrator(NpgsqlDataSource source, ILogger<DatabaseMigrator>? logger = null)
{
    private readonly ILogger<DatabaseMigrator> log = logger ?? NullLogger<DatabaseMigrator>.Instance;

    public Task<int> ApplyAsync(CancellationToken ct = default) => ApplyCoreAsync(DatabaseMigrations.All, true, ct);

    public Task<int> ApplyAsync(IReadOnlyList<DatabaseMigration> migrations, CancellationToken ct = default)
        => ApplyCoreAsync(migrations, false, ct);

    private async Task<int> ApplyCoreAsync(IReadOnlyList<DatabaseMigration> migrations, bool verifySchema, CancellationToken ct)
    {
        if (migrations.Count == 0 || migrations.Select(m => m.Version).Distinct().Count() != migrations.Count
            || migrations.Any(m => m.Version <= 0) || !migrations.Select(m => m.Version).SequenceEqual(migrations.Select(m => m.Version).Order()))
            throw new ArgumentException("Database migrations must have unique, increasing positive versions.", nameof(migrations));

        await using var connection = await source.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        // The lock must precede even CREATE TABLE IF NOT EXISTS: API and all
        // collectors can start together against a database with no journal yet.
        await Execute("SELECT pg_advisory_xact_lock(732820, 1)", connection, transaction, ct);
        await using (var baseline = new NpgsqlCommand("SELECT to_regclass('public.module') IS NOT NULL", connection, transaction))
        {
            if (await baseline.ExecuteScalarAsync(ct) is not true)
                throw new InvalidOperationException("TrackNet legacy schema is missing (public.module). Restore the legacy database before starting services.");
        }
        await Execute("""
            CREATE TABLE IF NOT EXISTS public.tracknet_schema_migration (
                version integer PRIMARY KEY,
                name text NOT NULL,
                checksum varchar(64) NOT NULL,
                applied_at timestamptz NOT NULL DEFAULT clock_timestamp()
            );
            """, connection, transaction, ct);

        var applied = new HashSet<int>();
        await using (var history = new NpgsqlCommand("SELECT version, name, checksum FROM public.tracknet_schema_migration ORDER BY version", connection, transaction))
        await using (var reader = await history.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                var version = reader.GetInt32(0);
                var migration = migrations.SingleOrDefault(m => m.Version == version)
                    ?? throw new InvalidOperationException($"Database migration {version} is newer than this application. Use an application version that supports this schema.");
                if (migration.Name != reader.GetString(1) || migration.Checksum != reader.GetString(2))
                    throw new InvalidOperationException($"Database migration {version} differs from its recorded checksum. Published migrations must not be edited.");
                applied.Add(version);
            }
        }

        foreach (var migration in migrations.Where(m => !applied.Contains(m.Version)))
        {
            log.LogInformation("Applying database migration {Version}: {Name}", migration.Version, migration.Name);
            try
            {
                await Execute(migration.Sql, connection, transaction, ct);
                await using var record = new NpgsqlCommand("""
                    INSERT INTO public.tracknet_schema_migration(version, name, checksum)
                    VALUES (@version, @name, @checksum)
                    """, connection, transaction);
                record.Parameters.AddWithValue("version", migration.Version);
                record.Parameters.AddWithValue("name", migration.Name);
                record.Parameters.AddWithValue("checksum", migration.Checksum);
                await record.ExecuteNonQueryAsync(ct);
            }
            catch (PostgresException error)
            {
                throw new InvalidOperationException($"Database migration {migration.Version} ({migration.Name}) failed (SQLSTATE {error.SqlState}). Pending schema changes will be rolled back; services must not start.", error);
            }
        }
        if (verifySchema) await SchemaCompatibility.VerifyAsync(connection, transaction, ct);
        await transaction.CommitAsync(ct);
        var current = migrations[^1].Version;
        log.LogInformation("TrackNet database schema ready: version {Version}; applied {Count} migration(s)", current, migrations.Count - applied.Count);
        return current;
    }

    private static async Task Execute(string sql, NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction) { CommandTimeout = 120 };
        await command.ExecuteNonQueryAsync(ct);
    }
}
