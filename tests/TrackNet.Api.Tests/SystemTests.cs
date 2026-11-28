using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace TrackNet.Api.Tests;

public sealed class SystemTests
{
    private static WebApplicationFactory<Program> Create(string connectionString = "") =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:tracknet"] = connectionString })));

    [Fact]
    public async Task MissingDatabaseDoesNotPreventApiStartupButFailsReadiness()
    {
        await using var factory = Create();
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/alive")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/health")).StatusCode);
        using var status = JsonDocument.Parse(await client.GetStringAsync("/api/system"));
        Assert.Equal("not-configured", status.RootElement.GetProperty("database").GetString());
        Assert.Equal("foundation", status.RootElement.GetProperty("stage").GetString());
    }

    [Fact]
    public async Task UnavailableDatabaseReturnsSafeStatusWithoutCredentials()
    {
        await using var factory = Create("Host=127.0.0.1;Port=1;Database=tracknet;Username=test;Password=secret-test-only;Timeout=1");
        using var client = factory.CreateClient();
        var response = await client.GetStringAsync("/api/system");
        Assert.DoesNotContain("secret-test-only", response);
        Assert.DoesNotContain("127.0.0.1", response);
        using var status = JsonDocument.Parse(response);
        Assert.Equal("unavailable", status.RootElement.GetProperty("database").GetString());
    }
}
