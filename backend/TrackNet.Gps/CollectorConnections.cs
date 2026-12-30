using TrackNet.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace TrackNet.Gps;

public sealed class CollectorConnections
{
    private readonly object gate = new();
    private readonly Dictionary<int, Registration> owners = new();
    public int[] Snapshot() { lock (gate) return owners.Keys.Order().ToArray(); }

    public ModuleReception[] Details()
    {
        lock (gate)
            return owners.Select(pair => new ModuleReception(pair.Key, pair.Value.Reception?.Snapshot())).ToArray();
    }

    // Register once per socket after authorization. Dispose before disposing its lifetime.
    public async ValueTask<IDisposable> ConnectedAsync(int moduleId, CancellationTokenSource lifetime, GpsReception? reception = null)
    {
        var current = new Registration(this, moduleId, lifetime) { Reception = reception };
        Task cancellation;
        lock (gate)
        {
            lifetime.Token.ThrowIfCancellationRequested();
            owners.TryGetValue(moduleId, out var previous);
            owners[moduleId] = current;
            // Mark the old token cancelled synchronously, run callbacks outside the lock.
            cancellation = previous?.Lifetime.CancelAsync() ?? Task.CompletedTask;
        }
        try
        {
            await cancellation;
            lifetime.Token.ThrowIfCancellationRequested();
            return current;
        }
        catch
        {
            current.Dispose();
            throw;
        }
    }

    private sealed class Registration(CollectorConnections owner, int id, CancellationTokenSource lifetime) : IDisposable
    {
        public GpsReception? Reception { get; init; }
        public CancellationTokenSource Lifetime => lifetime;

        public void Dispose()
        {
            lock (owner.gate)
            {
                // An old socket may finish cleanup after its successor has registered.
                if (owner.owners.GetValueOrDefault(id) == this) owner.owners.Remove(id);
            }
        }
    }
}

public static class CollectorConnectionEndpoints
{
    public static void MapCollectorConnections(this WebApplication app) =>
        app.MapGet("/internal/connections", (HttpContext context, IConfiguration config, CollectorConnections connections) =>
        {
            var key = config["Connections:Key"];
            if (string.IsNullOrEmpty(key) || context.Request.Headers["X-Collector-Key"] != key) return Results.Unauthorized();
            context.Response.Headers.CacheControl = "no-store";
            if (context.Request.Query["details"] == "true") return Results.Ok(connections.Details());
            return Results.Ok(connections.Snapshot());
        });
}
