using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace TrackNet.Gps;

public sealed class CollectorConnections
{
    private readonly object gate = new();
    private readonly Dictionary<int, int> counts = new();
    public int[] Snapshot() { lock (gate) return counts.Keys.Order().ToArray(); }
    public IDisposable Connected(int moduleId)
    {
        lock (gate) counts[moduleId] = counts.GetValueOrDefault(moduleId) + 1;
        return new Registration(this, moduleId);
    }
    private void Disconnected(int id)
    {
        lock (gate) { if (counts[id] == 1) counts.Remove(id); else counts[id]--; }
    }
    private sealed class Registration(CollectorConnections owner, int id) : IDisposable
    {
        private int disposed;
        public void Dispose() { if (Interlocked.Exchange(ref disposed, 1) == 0) owner.Disconnected(id); }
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
            return Results.Ok(connections.Snapshot());
        });
}
