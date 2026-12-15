using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace TrackNet.Api.Tests;

public sealed partial class AuthenticationTests
{
    private sealed class Renderer : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public static readonly byte[] Png = [137, 80, 78, 71, 13, 10, 26, 10, 1];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            Assert.Equal("http://tiles:8080/12/2395/1370.png", request.RequestUri!.AbsoluteUri);
            Assert.False(request.Headers.Contains("Cookie"));
            Assert.False(request.Headers.Contains("X-API-Key"));
            Assert.Null(request.Headers.Authorization);
            var content = new ByteArrayContent(Png);
            content.Headers.ContentType = new("image/png");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    [Fact]
    public async Task TilesRequireMapViewAndNeverForwardCredentialsOrQuery()
    {
        var directory = new Directory();
        directory.User = directory.User! with { Rights = JsonSerializer.Deserialize<JsonElement>("""{"map":{"view":true},"vehicles":{},"users":{}}""") };
        var renderer = new Renderer();
        await using var factory = Create(directory).WithWebHostBuilder(b =>
            b.UseSetting("Map:TileUpstream", "http://tiles:8080/{z}/{x}/{y}.png")
             .UseSetting("Map:Sources:0:Url", "http://old-tiles:8080/{z}/{x}/{y}.png")
             .ConfigureServices(s => s.AddHttpClient("MapTiles").ConfigurePrimaryHttpMessageHandler(() => renderer)));
        const string path = "/api/monitoring/tiles/12/2395/1370.png";
        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path)).StatusCode);
        using var client = Client(factory);
        var config = await client.GetStringAsync("/api/monitoring/config");
        Assert.Contains("/api/monitoring/tiles/{z}/{x}/{y}.png", config);
        using var document = JsonDocument.Parse(config);
        var source = document.RootElement.GetProperty("sources")[0];
        Assert.Equal(19, source.GetProperty("maxNativeZoom").GetInt32());
        Assert.DoesNotContain("tiles:8080", config);
        foreach (var invalid in new[] { "20/1/1", "3/8/1", "0/0/1", "5/-1/1" })
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/monitoring/tiles/{invalid}.png")).StatusCode);
        Assert.Equal(0, renderer.Calls);
        var result = await client.GetAsync(path + "?url=http://example.com");
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        Assert.Equal(Renderer.Png, await result.Content.ReadAsByteArrayAsync());
        Assert.True(result.Headers.CacheControl!.Private);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(path)).StatusCode);
        directory.User = directory.User with { Rights = JsonSerializer.Deserialize<JsonElement>("""{"map":{},"vehicles":{},"users":{}}""") };
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(path)).StatusCode);
        Assert.Equal(1, renderer.Calls);
    }

    [Fact]
    public async Task EmptyTileUrlDisablesTheLayerWithoutExternalFallback()
    {
        var directory = new Directory();
        directory.User = directory.User! with { Rights = JsonSerializer.Deserialize<JsonElement>("""{"map":{"view":true},"vehicles":{},"users":{}}""") };
        await using var factory = Create(directory).WithWebHostBuilder(b => b.UseSetting("Map:TileUpstream", ""));
        using var client = Client(factory);
        Assert.Contains("\"sources\":[]", await client.GetStringAsync("/api/monitoring/config"));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/monitoring/tiles/0/0/0.png")).StatusCode);
    }
}
