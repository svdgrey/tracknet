using Npgsql;

namespace TrackNet.Gps;

public sealed partial class PostgresGpsStore
{
    // Identifiers contain only DateTime digits, never text received from a device.
    private static string MonthTableName(DateTime time) => $"position_y{time.Year}m{time.Month}";

    private async Task PrepareMonthTables(
        NpgsqlConnection connection, IEnumerable<GpsRecord> records, CancellationToken ct)
    {
        var months = records
            .Select(record => TimeZoneInfo.ConvertTime(record.Time, legacyZone).DateTime)
            .Select(time => new DateTime(time.Year, time.Month, 1))
            .Distinct()
            .Order();

        await using var transaction = await connection.BeginTransactionAsync(ct);
        foreach (var month in months)
        {
            await EnsurePartition(connection, transaction, month, ct);
        }
        await transaction.CommitAsync(ct);
    }

    private async Task EnsurePartition(
        NpgsqlConnection connection, NpgsqlTransaction transaction, DateTime time, CancellationToken ct)
    {
        var table = MonthTableName(time);
        // Read the catalog on each check, including after waiting for another
        // transaction to commit its DDL. Do not reuse a resolved regclass lookup.
        await using var check = Command(connection, transaction, """
            SELECT EXISTS (
                SELECT 1 FROM pg_catalog.pg_class relation
                JOIN pg_catalog.pg_namespace schema ON schema.oid = relation.relnamespace
                WHERE schema.nspname = 'public' AND relation.relname = @name
            )
            """, ("name", table));
        if ((bool)(await check.ExecuteScalarAsync(ct))!)
        {
            return;
        }
        if (!createPartitions)
        {
            throw new InvalidOperationException("GPS month table is missing. Prepare it or enable Gps:CreatePartitions.");
        }

        // Another collector may create this month while we wait for the DDL lock.
        await using var guard = Command(connection, transaction, "SELECT pg_advisory_xact_lock(817364, 0)");
        await guard.ExecuteNonQueryAsync(ct);
        if ((bool)(await check.ExecuteScalarAsync(ct))!)
        {
            return;
        }

        var monthStart = new DateTime(time.Year, time.Month, 1);
        var nextMonthStart = monthStart.AddMonths(1);
        // Legacy inheritance/rules layout, without the removed WITH OIDS option.
        // Existing tables and their indexes/rules are left untouched.
        await using var create = Command(connection, transaction, FormattableString.Invariant($"""
            CREATE TABLE public.{table} (
                UNIQUE (time, mobile_id),
                CHECK (
                    time >= TIMESTAMP '{monthStart:yyyy-MM-dd}'
                    AND time < TIMESTAMP '{nextMonthStart:yyyy-MM-dd}'
                )
            ) INHERITS (public.position);

            CREATE INDEX {table}_idx ON public.{table} (time DESC);

            CREATE RULE position_insert_y{time.Year}m{time.Month}
                AS ON INSERT TO public.position
                WHERE NEW.time >= TIMESTAMP '{monthStart:yyyy-MM-dd}'
                    AND NEW.time < TIMESTAMP '{nextMonthStart:yyyy-MM-dd}'
                DO INSTEAD INSERT INTO public.{table} VALUES (NEW.*);
            """));
        await create.ExecuteNonQueryAsync(ct);
    }
}
