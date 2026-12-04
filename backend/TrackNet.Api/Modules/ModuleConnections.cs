namespace TrackNet.Api.Modules;

// No persisted fallback or positive cache: an unavailable receiver cannot prove a live connection.
public sealed class ModuleConnections(HttpClient client, IConfiguration configuration, ILogger<ModuleConnections> logger)
{
    public async Task<HashSet<int>> Read(CancellationToken ct)
    {
        var urls = configuration.GetSection("Connections:Collectors").Get<string[]>() ?? [];
        var key = configuration["Connections:Key"];
        if (string.IsNullOrEmpty(key)) return [];
        var results = await Task.WhenAll(urls.Select(async url =>
        {
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(TimeSpan.FromSeconds(2));
                using var request = new HttpRequestMessage(HttpMethod.Get, url.TrimEnd('/') + "/internal/connections");
                request.Headers.Add("X-Collector-Key", key);
                using var response = await client.SendAsync(request, deadline.Token);
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadFromJsonAsync<int[]>(deadline.Token) ?? [];
            }
            catch (Exception ex) when ((ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException) && !ct.IsCancellationRequested)
            {
                logger.LogWarning("Collector connection status unavailable ({Type})", ex.GetType().Name);
                return Array.Empty<int>();
            }
        }));
        return results.SelectMany(x => x).ToHashSet();
    }
}
