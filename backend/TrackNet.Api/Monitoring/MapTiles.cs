using System.Net;
using System.Globalization;
using Microsoft.Extensions.Caching.Memory;

namespace TrackNet.Api.Monitoring;

internal sealed class MapTiles : IDisposable
{
    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 32 * 1024 * 1024 });
    public void Dispose() => cache.Dispose();
    public const int MaxZoom = 19;
    public const string Path = "/api/monitoring/tiles/{z}/{x}/{y}.png";
    private readonly string? template;

    public MapTiles(IConfiguration configuration)
    {
        template = configuration["Map:TileUpstream"]?.Trim();
        if (string.IsNullOrEmpty(template)) return;
        if (!template.Contains("{z}") || !template.Contains("{x}") || !template.Contains("{y}") ||
            !Uri.TryCreate(Expand(0, 0, 0), UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || uri.UserInfo != "" || uri.Fragment != "" ||
            Expand(0, 0, 0).IndexOfAny(['{', '}', '\\']) >= 0)
            throw new InvalidOperationException("Map:TileUpstream must be an HTTP(S) XYZ tile template.");
    }

    private string Expand(int z, int x, int y) => template!
        .Replace("{z}", z.ToString(CultureInfo.InvariantCulture))
        .Replace("{x}", x.ToString(CultureInfo.InvariantCulture))
        .Replace("{y}", y.ToString(CultureInfo.InvariantCulture));

    public async Task<IResult> Get(int z, int x, int y, HttpContext context, IHttpClientFactory clients, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        if (string.IsNullOrEmpty(template) || z is < 0 or > MaxZoom || x < 0 || y < 0 || x >= (1 << z) || y >= (1 << z))
            return Results.NotFound();

        // Authorization runs before every lookup, including cache hits.
        var key = (z, x, y);
        if (cache.TryGetValue(key, out byte[]? hit) && hit != null) return Results.File(hit, "image/png");
        using var client = clients.CreateClient(nameof(MapTiles));
        try
        {
            using var response = await client.GetAsync(Expand(z, x, y), ct);
            if (response.StatusCode == HttpStatusCode.NotFound) return Results.NotFound();
            if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentType?.MediaType != "image/png")
                return Results.StatusCode(502);
            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            if (!bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[137, 80, 78, 71, 13, 10, 26, 10]))
                return Results.StatusCode(502);
            var policy = response.Headers.CacheControl;
            var ttl = policy?.SharedMaxAge ?? policy?.MaxAge ?? TimeSpan.FromMinutes(10);
            if (policy is not { NoStore: true } and not { NoCache: true } and not { Private: true } && ttl > TimeSpan.Zero)
                cache.Set(key, bytes, new MemoryCacheEntryOptions().SetSize(bytes.Length + 128)
                    .SetAbsoluteExpiration(ttl > TimeSpan.FromDays(7) ? TimeSpan.FromDays(7) : ttl));
            return Results.File(bytes, "image/png");
        }
        catch (HttpRequestException) { return Results.StatusCode(502); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Results.StatusCode(504); }
    }
}
