using System.IO.Pipelines;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using TrackNet.Api.Authentication;
using TrackNet.Api.Modules;
using TrackNet.Api.Users;
using TrackNet.Gps.Tracing;
using Xunit;

namespace TrackNet.Api.Tests;

public sealed class ModuleTraceApiTests
{
    private sealed class Users(bool edit = true) : IUserDirectory
    {
        public Task<CurrentUser?> FindEnabledAsync(int id, CancellationToken ct) => Task.FromResult<CurrentUser?>(
            new(42, "trace-admin", "Trace", "Admin", "ROLE_USER", 1,
                JsonSerializer.SerializeToElement(new { map = new { }, users = new { }, vehicles = new { view = true, edit }, modules = new { view = true, edit } })));
    }
    private sealed class Access(bool system = true) : IModuleTraceAccess
    {
        public Task<TraceModule> Check(CurrentUser actor, int moduleId, CancellationToken ct)
        {
            if (!system) throw new ManagementException(403, "System group required.");
            return Task.FromResult(new TraceModule(moduleId, "test-device", null, "Test"));
        }
    }
    private sealed class Collector : HttpMessageHandler
    {
        public readonly Pipe Pipe = new();
        public int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("http://collector/internal/trace/42", request.RequestUri!.ToString());
            Assert.Equal("test-key", request.Headers.GetValues("X-Collector-Key").Single());
            Interlocked.Increment(ref Requests);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(Pipe.Reader.AsStream()) });
        }
        public Task Write(string text) => Pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes(text)).AsTask();
    }
    private static WebApplicationFactory<Program> Factory(Collector collector, bool edit = true, bool system = true)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["Connections:Key"] = "test-key", ["Connections:Collectors:0"] = "http://collector" }).Build();
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IUserDirectory>(); services.AddSingleton<IUserDirectory>(new Users(edit));
            services.RemoveAll<IModuleTraceAccess>(); services.AddSingleton<IModuleTraceAccess>(new Access(system));
            services.RemoveAll<ITicketStore>(); services.AddSingleton<ITicketStore, TestTicketStore>();
            services.RemoveAll<ModuleTraceRelay>(); services.AddSingleton(new ModuleTraceRelay(new HttpClient(collector), config));
            foreach (var registration in services.Where(s => s.ImplementationType == typeof(SessionCleanup)).ToArray()) services.Remove(registration);
            services.RemoveAll<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>();
            services.AddSingleton<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider());
        }));
    }
    private static async Task<(HttpClient client, string key)> Client(WebApplicationFactory<Program> factory)
    {
        var client = factory.CreateClient(new() { AllowAutoRedirect = false, HandleCookies = false });
        var options = factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(AuthenticationExtensions.CookieScheme);
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(AuthenticationExtensions.UserIdClaim, "42")], AuthenticationExtensions.CookieScheme)),
            new AuthenticationProperties { ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(10) }, AuthenticationExtensions.CookieScheme);
        var key = await options.SessionStore!.StoreAsync(ticket);
        var reference = new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("Microsoft.AspNetCore.Authentication.Cookies-SessionId", key)], AuthenticationExtensions.CookieScheme)), AuthenticationExtensions.CookieScheme);
        client.DefaultRequestHeaders.Add("Cookie", "tracknet-session=" + options.TicketDataFormat.Protect(reference));
        return (client, key);
    }

    [Theory]
    [InlineData(false, true, true, 401)]
    [InlineData(true, false, true, 403)]
    [InlineData(true, true, false, 403)]
    public async Task TraceRequiresAuthenticationEditRightsAndSystemAccess(bool signedIn, bool edit, bool system, int expected)
    {
        using var collector = new Collector(); await using var factory = Factory(collector, edit, system);
        using var client = signedIn ? (await Client(factory)).client : factory.CreateClient(new() { AllowAutoRedirect = false });
        using var response = await client.GetAsync("/api/modules/42/trace/events");
        Assert.Equal(expected, (int)response.StatusCode); Assert.Equal(0, collector.Requests);
    }

    [Fact]
    public async Task LiveStreamForwardsJsonAndStopsAfterServerSideLogout()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var collector = new Collector(); await using var factory = Factory(collector);
        var (client, key) = await Client(factory); using var owned = client;
        using var response = await client.GetAsync("/api/modules/42/trace/events", HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode); Assert.Equal("text/event-stream", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("no", response.Headers.GetValues("X-Accel-Buffering").Single());
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(deadline.Token));
        await Until(reader, "event: ready", deadline.Token);
        await collector.Write("{\"moduleId\":42,\"direction\":\"rx\",\"packet\":{\"rawHex\":\"D70000\"}}\n");
        await Until(reader, "event: packet", deadline.Token);
        Assert.Contains("D70000", await reader.ReadLineAsync(deadline.Token));
        await factory.Services.GetRequiredService<ITicketStore>().RemoveAsync(key);
        await Until(reader, "event: denied", deadline.Token);
    }

    [Fact]
    public async Task CollectorStreamRequiresInternalKeyAndUnsubscribesOnClose()
    {
        var builder = WebApplication.CreateBuilder(); builder.WebHost.UseTestServer();
        builder.Configuration["Connections:Key"] = "test-key";
        var hub = new DeviceTraceHub("test", TraceWireFormat.Legacy, (_, _) => new("test", null));
        builder.Services.AddSingleton(hub);
        await using var app = builder.Build(); app.MapDeviceTrace(); await app.StartAsync();
        using var client = app.GetTestClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/internal/trace/42")).StatusCode);
        client.DefaultRequestHeaders.Add("X-Collector-Key", "test-key");
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using (var response = await client.GetAsync("/internal/trace/42", HttpCompletionOption.ResponseHeadersRead, ct.Token))
        { Assert.True(hub.Watching(42)); }
        while (hub.Watching(42)) await Task.Delay(10, ct.Token);
        Assert.False(hub.Watching(42));
    }
    private static async Task Until(StreamReader reader, string expected, CancellationToken ct)
    {
        while (await reader.ReadLineAsync(ct) is { } line) if (line == expected) return;
        Assert.Fail($"Stream ended before {expected}");
    }
}
