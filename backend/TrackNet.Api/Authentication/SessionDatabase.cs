using Npgsql;
using TrackNet.Data.Migrations;

namespace TrackNet.Api.Authentication;

// Standalone stores use the same versioned migrations as service startup.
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
            await new DatabaseMigrator(Source).ApplyAsync(ct).ConfigureAwait(false);
            initialized = true;
        }
        finally { schemaLock.Release(); }
    }
}
