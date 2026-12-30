using System.Text.Json;
using TrackNet.Data;

namespace TrackNet.Api.Modules;

// No persisted fallback or positive cache: an unavailable receiver cannot prove a live connection.
public sealed class ModuleConnections(HttpClient client, IConfiguration configuration, ILogger<ModuleConnections> logger)
{
    public async Task<HashSet<int>> Read(CancellationToken ct) => (await ReadDetails(ct)).Keys.ToHashSet();

    public async Task<Dictionary<int, GpsIssue?>> ReadDetails(CancellationToken ct)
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
                using var request = new HttpRequestMessage(HttpMethod.Get, url.TrimEnd('/') + "/internal/connections?details=true");
                request.Headers.Add("X-Collector-Key", key);
                using var response = await client.SendAsync(request, deadline.Token);
                response.EnsureSuccessStatusCode();
                // Older collectors ignore the query parameter and return plain IDs.
                var data = await response.Content.ReadFromJsonAsync<JsonElement[]>(deadline.Token) ?? [];
                return data.Select(row => row.ValueKind == JsonValueKind.Number && row.TryGetInt32(out var id)
                    ? new ModuleReception(id, null)
                    : row.Deserialize<ModuleReception>(JsonSerializerOptions.Web) ?? throw new JsonException()).ToArray();
            }
            catch (Exception ex) when ((ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException) && !ct.IsCancellationRequested)
            {
                logger.LogWarning("Collector connection status unavailable ({Type})", ex.GetType().Name);
                return Array.Empty<ModuleReception>();
            }
        }));
        return results.SelectMany(x => x).GroupBy(x => x.ModuleId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.GpsIssue).FirstOrDefault(issue => issue != null));
    }
}
