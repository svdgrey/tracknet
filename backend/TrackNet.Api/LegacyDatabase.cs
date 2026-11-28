using Npgsql;

namespace TrackNet.Api;

// Owns a single pooled data source; optional configuration lets the scaffold start without a database.
public sealed class LegacyDatabase : IAsyncDisposable
{
    public NpgsqlDataSource? Source { get; }

    public LegacyDatabase(IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("tracknet");
        if (!string.IsNullOrWhiteSpace(connectionString))
            Source = NpgsqlDataSource.Create(connectionString);
    }

    public ValueTask DisposeAsync() => Source?.DisposeAsync() ?? ValueTask.CompletedTask;
}
