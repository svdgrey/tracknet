using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Xunit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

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
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/system")).StatusCode);
        var report = await factory.Services.GetRequiredService<HealthCheckService>().CheckHealthAsync();
        Assert.Equal("not-configured", report.Entries["postgresql"].Description);
    }

    [Fact]
    public async Task UnavailableDatabaseBlocksStartupWithoutLeakingPassword()
    {
        await using var factory = Create("Host=127.0.0.1;Port=1;Database=tracknet;Username=test;Password=secret-test-only;Timeout=1");
        var error = Assert.ThrowsAny<Npgsql.NpgsqlException>(() => factory.CreateClient());
        Assert.DoesNotContain("secret-test-only", error.ToString());
    }
}
