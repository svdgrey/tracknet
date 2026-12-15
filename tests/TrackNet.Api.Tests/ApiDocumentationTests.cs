using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace TrackNet.Api.Tests;

public sealed partial class AuthenticationTests
{
    [Fact]
    public async Task DocumentationRequiresSessionAndCoversEveryApiEndpoint()
    {
        await using var factory = Create(new Directory()).WithWebHostBuilder(b =>
            b.UseSetting("Authentication:CookieName", "test-tracknet"));
        using var anonymous = factory.CreateClient();
        foreach (var url in new[] { "/api/docs/", "/api/docs-config.js", "/api/openapi/v1.json" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(url)).StatusCode);

        using var client = Client(factory);
        var redirect = await client.GetAsync("/api/docs");
        Assert.Equal("/api/docs/", new Uri(redirect.RequestMessage!.RequestUri!, redirect.Headers.Location!).AbsolutePath);
        var html = await client.GetStringAsync("/api/docs/");
        Assert.Contains("VITEX TRACKNET API Documentation", html);
        Assert.Contains("/api/docs-config.js", html);
        Assert.Contains("api/openapi/v1.json", html);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/docs/scalar.js")).StatusCode);
        var config = await client.GetStringAsync("/api/docs-config.js");
        Assert.Contains("customFetch", config);
        Assert.Contains("url: location.origin", config);
        var response = await client.GetAsync("/api/openapi/v1.json");
        var json = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, json);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.Equal("/", Assert.Single(root.GetProperty("servers").EnumerateArray()).GetProperty("url").GetString());
        var scheme = root.GetProperty("components").GetProperty("securitySchemes").GetProperty("TrackNetSession");
        Assert.Equal("cookie", scheme.GetProperty("in").GetString());
        Assert.Equal("test-tracknet", scheme.GetProperty("name").GetString());
        var paths = root.GetProperty("paths");
        var routes = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api/") == true &&
                        !e.RoutePattern.RawText.StartsWith("/api/docs") && !e.RoutePattern.RawText.StartsWith("/api/openapi/"));
        foreach (var route in routes)
        {
            var path = Regex.Replace(route.RoutePattern.RawText!, ":(int|guid)", "").TrimEnd('/');
            Assert.True(paths.TryGetProperty(path, out var entry), path);
            foreach (var method in route.Metadata.GetRequiredMetadata<HttpMethodMetadata>().HttpMethods)
            {
                var op = entry.GetProperty(method.ToLowerInvariant());
                Assert.True(op.TryGetProperty("summary", out var summary) && !string.IsNullOrWhiteSpace(summary.GetString()), method + " " + path);
                Assert.False(string.IsNullOrWhiteSpace(op.GetProperty("description").GetString()));
                Assert.NotEmpty(op.GetProperty("tags").EnumerateArray());
                var acceptsKey = !path.StartsWith("/api/management/") && !path.Contains("/trace") &&
                                 !path.Contains("/positions") &&
                                 (!path.StartsWith("/api/auth/") || path == "/api/auth/me");
                Assert.Equal(acceptsKey, op.TryGetProperty("security", out var security) &&
                    security.EnumerateArray().Any(s => s.TryGetProperty("TrackNetApiKey", out _)));
                if (method != "GET")
                    Assert.Contains(op.GetProperty("parameters").EnumerateArray(),
                        p => p.GetProperty("name").GetString() == "X-XSRF-TOKEN" &&
                             (p.TryGetProperty("required", out var required) && required.GetBoolean()) == !acceptsKey);
                if (path != "/api/auth/login" && path != "/api/auth/csrf")
                    Assert.True(op.GetProperty("security")[0].TryGetProperty("TrackNetSession", out _));
                else Assert.False(op.TryGetProperty("security", out _));
            }
        }
        Assert.False(paths.TryGetProperty("/health", out _));
        Assert.False(paths.TryGetProperty("/api/docs-config.js", out _));
        Assert.Contains("LoginRequest", paths.GetProperty("/api/auth/login").GetProperty("post").GetProperty("requestBody").ToString());
        Assert.Contains("If-Match", paths.GetProperty("/api/vehicles/{id}").GetProperty("delete").ToString());
        Assert.Contains("vehicles.edit", paths.GetProperty("/api/vehicles/{id}").GetProperty("put").GetProperty("description").GetString());
        Assert.Contains("text/event-stream", paths.GetProperty("/api/modules/{id}/trace/events").GetProperty("get").ToString());
        Assert.Contains("image/jpeg", paths.GetProperty("/api/vehicles/{id}/photo").GetProperty("get").ToString());
        Assert.Contains("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            paths.GetProperty("/api/report-jobs/{id}/file").GetProperty("get").ToString());
        var report = paths.GetProperty("/api/reports/trips").GetProperty("get").GetProperty("responses").GetProperty("200").GetProperty("content");
        Assert.Contains("TripReportData", report.GetProperty("application/json").ToString());
        Assert.True(report.TryGetProperty("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", out _));
    }
}
