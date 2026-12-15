using Npgsql;

namespace TrackNet.Data.Migrations;

/// <summary>Adopt manually created tables only if their columns are compatible.</summary>
internal static class SchemaCompatibility
{
    private static readonly IReadOnlyDictionary<string, string[]> Keys = new Dictionary<string, string[]>
    {
        ["tracknet_identity_user"] = ["id"],
        ["tracknet_api_key"] = ["id"],
        ["tracknet_integration_key"] = ["id"],
        ["tracknet_gps_io"] = ["mobile_id", "time", "source"],
        ["tracknet_fuel_calibration"] = ["mobile_id"],
        ["report_job"] = ["id"],
        ["report_part"] = ["job_id", "vehicle_id"],
        ["tracknet_auth_session"] = ["key_hash"],
        ["tracknet_data_protection_key"] = ["id"],
        ["tracknet_device_outbox"] = ["id"],
        ["tracknet_device_inbox"] = ["id"]
    };
    private static readonly IReadOnlyDictionary<string, string> Columns = new Dictionary<string, string>
    {
        ["tracknet_identity_user.id"] = "int4",
        ["tracknet_api_key.id"] = "uuid",
        ["tracknet_api_key.user_id"] = "int4",
        ["tracknet_api_key.name"] = "varchar",
        ["tracknet_api_key.key_hash"] = "bytea",
        ["tracknet_api_key.read_only"] = "bool",
        ["tracknet_api_key.created_at"] = "timestamptz",
        ["tracknet_api_key.expires_at"] = "timestamptz",
        ["tracknet_api_key.last_used_at"] = "timestamptz",
        ["tracknet_api_key.revoked_at"] = "timestamptz",
        ["tracknet_integration_key.id"] = "uuid",
        ["tracknet_integration_key.actor_id"] = "int4",
        ["tracknet_integration_key.rights"] = "text",
        ["tracknet_integration_key.vehicle_group_ids"] = "_int4",
        ["tracknet_integration_key.revision"] = "int4",
        ["tracknet_integration_key.name"] = "varchar",
        ["tracknet_integration_key.key_hash"] = "bytea",
        ["tracknet_integration_key.read_only"] = "bool",
        ["tracknet_integration_key.created_at"] = "timestamptz",
        ["tracknet_integration_key.expires_at"] = "timestamptz",
        ["tracknet_integration_key.last_used_at"] = "timestamptz",
        ["tracknet_integration_key.revoked_at"] = "timestamptz",
        ["tracknet_identity_user.username"] = "varchar",
        ["tracknet_identity_user.normalized_username"] = "varchar",
        ["tracknet_identity_user.password_hash"] = "text",
        ["tracknet_identity_user.security_stamp"] = "text",
        ["tracknet_identity_user.concurrency_stamp"] = "text",
        ["tracknet_identity_user.access_failed_count"] = "int4",
        ["tracknet_identity_user.lockout_end"] = "timestamptz",
        ["tracknet_identity_user.keycloak_id"] = "text",
        ["module.manufacturer"] = "varchar",
        ["module.device_name"] = "varchar",
        ["module.accept_data"] = "bool",
        ["tracknet_gps_io.mobile_id"] = "int4",
        ["tracknet_gps_io.time"] = "timestamp",
        ["tracknet_gps_io.source"] = "varchar",
        ["tracknet_gps_io.payload"] = "jsonb",
        ["tracknet_fuel_calibration.mobile_id"] = "int4",
        ["tracknet_fuel_calibration.module_id"] = "int4",
        ["tracknet_fuel_calibration.version"] = "uuid",
        ["tracknet_fuel_calibration.curves"] = "jsonb",
        ["report_job.id"] = "uuid",
        ["report_job.owner_id"] = "int4",
        ["report_job.request"] = "jsonb",
        ["report_job.fingerprint"] = "text",
        ["report_job.status"] = "text",
        ["report_job.created_at"] = "timestamptz",
        ["report_job.updated_at"] = "timestamptz",
        ["report_job.completed"] = "int4",
        ["report_job.total"] = "int4",
        ["report_job.stage"] = "text",
        ["report_job.error"] = "text",
        ["report_job.worker"] = "uuid",
        ["report_job.lease_until"] = "timestamptz",
        ["report_job.file"] = "bytea",
        ["report_job.file_name"] = "text",
        ["report_part.job_id"] = "uuid",
        ["report_part.vehicle_id"] = "int4",
        ["report_part.data"] = "jsonb",
        ["tracknet_auth_session.key_hash"] = "text",
        ["tracknet_auth_session.ticket"] = "bytea",
        ["tracknet_auth_session.expires_at"] = "timestamptz",
        ["tracknet_auth_session.created_at"] = "timestamptz",
        ["tracknet_data_protection_key.id"] = "int8",
        ["tracknet_data_protection_key.friendly_name"] = "text",
        ["tracknet_data_protection_key.xml"] = "text",
        ["tracknet_device_outbox.id"] = "uuid",
        ["tracknet_device_outbox.device_id"] = "text",
        ["tracknet_device_outbox.payload"] = "jsonb",
        ["tracknet_device_outbox.state"] = "text",
        ["tracknet_device_outbox.created_at"] = "timestamptz",
        ["tracknet_device_outbox.expires_at"] = "timestamptz",
        ["tracknet_device_outbox.attempts"] = "int4",
        ["tracknet_device_outbox.lease_token"] = "uuid",
        ["tracknet_device_outbox.lease_until"] = "timestamptz",
        ["tracknet_device_outbox.error_code"] = "text",
        ["tracknet_device_outbox.updated_at"] = "timestamptz",
        ["tracknet_device_inbox.id"] = "uuid",
        ["tracknet_device_inbox.device_id"] = "text",
        ["tracknet_device_inbox.payload"] = "jsonb",
        ["tracknet_device_inbox.received_at"] = "timestamptz",
        ["tracknet_device_inbox.processed_at"] = "timestamptz",
        ["tracknet_device_inbox.lease_token"] = "uuid",
        ["tracknet_device_inbox.lease_until"] = "timestamptz"
    };

    public static async Task VerifyAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT table_name || '.' || column_name, udt_name
            FROM information_schema.columns WHERE table_schema='public' AND table_name=ANY(@tables)
            """, connection, transaction);
        command.Parameters.AddWithValue("tables", Columns.Keys.Select(key => key.Split('.')[0]).Distinct().ToArray());
        var actual = new Dictionary<string, string>();
        await using (var reader = await command.ExecuteReaderAsync(ct))
            while (await reader.ReadAsync(ct)) actual.Add(reader.GetString(0), reader.GetString(1));
        foreach (var (column, expected) in Columns)
        {
            // Historical manual scripts sometimes used text instead of varchar.
            if (!actual.TryGetValue(column, out var type) || (type != expected && !(expected == "varchar" && type == "text")))
                throw new InvalidOperationException($"Incompatible database column public.{column}: expected {expected}, found {type ?? "missing"}. No data was changed; resolve the schema mismatch explicitly.");
        }
        foreach (var (table, columns) in Keys)
        {
            await using var key = new NpgsqlCommand("""
                SELECT EXISTS (
                    SELECT 1 FROM pg_index i
                    WHERE i.indrelid=to_regclass(@table) AND i.indisunique AND i.indisvalid
                        AND i.indisready AND i.indimmediate AND i.indpred IS NULL
                        AND ARRAY(SELECT a.attname::text
                            FROM unnest(i.indkey) WITH ORDINALITY AS k(attnum, ord)
                            JOIN pg_attribute a ON a.attrelid=i.indrelid AND a.attnum=k.attnum
                            WHERE k.ord <= i.indnkeyatts ORDER BY k.ord)=@columns
                )
                """, connection, transaction);
            key.Parameters.AddWithValue("table", "public." + table);
            key.Parameters.AddWithValue("columns", columns);
            if (await key.ExecuteScalarAsync(ct) is not true)
                throw new InvalidOperationException($"Incompatible database table public.{table}: missing unique key ({string.Join(", ", columns)}). Existing data was not modified.");
        }
    }
}
