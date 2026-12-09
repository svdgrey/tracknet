using Npgsql;

namespace TrackNet.Api.Authentication;

// Only the new authentication tables are initialized here; legacy user tables are untouched.
public sealed class SessionDatabase(LegacyDatabase database)
{
    private readonly SemaphoreSlim schemaLock = new(1);
    private volatile bool initialized;
    public bool IsConfigured => database.Source is not null;
    public NpgsqlDataSource Source => database.Source
        ?? throw new InvalidOperationException("Authentication requires ConnectionStrings:tracknet.");

    public async Task EnsureSchema(CancellationToken ct)
    {
        if (initialized) return;
        await schemaLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (initialized) return;
            await using var connection = await Source.OpenConnectionAsync(ct).ConfigureAwait(false);
            await using var transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using var command = new NpgsqlCommand("""
                SELECT pg_advisory_xact_lock(732819, 1);
                CREATE TABLE IF NOT EXISTS public.tracknet_auth_session (
                    key_hash text PRIMARY KEY,
                    ticket bytea NOT NULL,
                    expires_at timestamptz NOT NULL,
                    created_at timestamptz NOT NULL DEFAULT clock_timestamp()
                );
                CREATE INDEX IF NOT EXISTS tracknet_auth_session_expiry
                    ON public.tracknet_auth_session(expires_at);
                CREATE TABLE IF NOT EXISTS public.tracknet_data_protection_key (
                    id bigserial PRIMARY KEY,
                    friendly_name text NOT NULL,
                    xml text NOT NULL
                );
                """, connection, transaction);
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            initialized = true;
        }
        finally { schemaLock.Release(); }
    }
}
