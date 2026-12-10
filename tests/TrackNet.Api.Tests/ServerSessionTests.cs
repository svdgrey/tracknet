using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Npgsql;
using TrackNet.Api.Authentication;
using Xunit;
using Xunit.Abstractions;

namespace TrackNet.Api.Tests;

public sealed class SessionDatabaseFactAttribute : FactAttribute
{
    public SessionDatabaseFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TRACKNET_SESSION_TEST_CONNECTION")))
            Skip = "Requires a disposable PostgreSQL server via TRACKNET_SESSION_TEST_CONNECTION (creates isolated databases).";
    }
}

public sealed class ServerSessionTests(ITestOutputHelper output)
{
    private const string Scheme = AuthenticationExtensions.CookieScheme;
    private const string LogoutToken = "logout-hint-for-test";

    private static AuthenticationTicket Ticket() => new(new ClaimsPrincipal(new ClaimsIdentity(
        [new Claim(AuthenticationExtensions.UserIdClaim, "42"), new Claim("sub", "test-subject"),
         new Claim("large-claim", new string('x', 16000))], Scheme)),
        new AuthenticationProperties { IssuedUtc = DateTimeOffset.UtcNow, ExpiresUtc = DateTimeOffset.UtcNow.AddHours(8) }, Scheme);

    private sealed class Directory : IUserDirectory
    {
        public CurrentUser User { get; set; } = new(42, "test", "Test", "User", "ROLE_USER", 1,
            JsonSerializer.Deserialize<JsonElement>("{\"map\":{\"view\":true}}"));
        public Task<CurrentUser?> FindEnabledAsync(int id, CancellationToken ct) => Task.FromResult<CurrentUser?>(id == 42 ? User : null);
    }

    private static async Task<WebApplication> Start(string connection, Directory directory)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:tracknet"] = connection,
            ["Authentication:Authority"] = "https://identity.test/realms/tracknet",
            ["Authentication:PublicOrigin"] = "https://tracknet.test"
        });
        builder.AddTrackNetAuthentication();
        builder.Services.RemoveAll<IUserDirectory>();
        builder.Services.AddSingleton<IUserDirectory>(directory);
        builder.Services.Configure<OpenIdConnectOptions>(AuthenticationExtensions.OidcScheme, options =>
            options.Configuration = new OpenIdConnectConfiguration { EndSessionEndpoint = "https://identity.test/logout" });
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapTrackNetAuthentication();
        // Test-only login stands in for the validated OIDC callback, using the real cookie handler.
        app.MapGet("/test/login", async (HttpContext context) =>
        {
            var ticket = Ticket();
            ticket.Properties.StoreTokens([new AuthenticationToken { Name = "id_token", Value = LogoutToken }]);
            await context.SignInAsync(Scheme, ticket.Principal, ticket.Properties);
        }).AllowAnonymous();
        await app.StartAsync();
        return app;
    }

    private static HttpClient Client(WebApplication app, string? cookie = null)
    {
        var client = app.GetTestClient();
        client.BaseAddress = new Uri("https://tracknet.test");
        if (cookie is not null) client.DefaultRequestHeaders.Add("Cookie", cookie);
        return client;
    }

    [SessionDatabaseFact]
    public async Task SmallCookieSurvivesApiReplacementAndLogoutRevokesItWithProviderHint()
    {
        await using var database = await TestDatabase.Create();
        var directory = new Directory();
        string cookie;
        await using (var first = await Start(database.Connection, directory))
        {
            using var client = Client(first);
            var login = await client.GetAsync("/test/login");
            var header = Assert.Single(login.Headers.GetValues("Set-Cookie"));
            cookie = header.Split(';')[0];
            Assert.True(cookie.Length < 1000, $"Cookie size: {cookie.Length}");
            Assert.DoesNotContain("chunks-", cookie);
            Assert.Contains("httponly", header.ToLowerInvariant());
            Assert.Contains("secure", header.ToLowerInvariant());
            var options = first.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(Scheme);
            var reference = options.TicketDataFormat.Unprotect(cookie[(cookie.IndexOf('=') + 1)..])!;
            var claim = Assert.Single(reference.Principal.Claims);
            Assert.Equal("Microsoft.AspNetCore.Authentication.Cookies-SessionId", claim.Type);
            Assert.Empty(reference.Properties.GetTokens());
            output.WriteLine($"Cookie name+value: {cookie.Length} bytes; source claim: 16000 characters.");
        }

        await using var second = await Start(database.Connection, directory);
        using var authenticated = Client(second, cookie);
        Assert.Equal(HttpStatusCode.OK, (await authenticated.GetAsync("/api/auth/me")).StatusCode);
        var csrf = await authenticated.GetAsync("/api/auth/csrf");
        var csrfCookies = csrf.Headers.GetValues("Set-Cookie").Select(h => h.Split(';')[0]).ToArray();
        var requestToken = Uri.UnescapeDataString(csrfCookies.Single(c => c.StartsWith("XSRF-TOKEN="))["XSRF-TOKEN=".Length..]);
        authenticated.DefaultRequestHeaders.Remove("Cookie");
        authenticated.DefaultRequestHeaders.Add("Cookie", string.Join("; ", new[] { cookie }.Concat(csrfCookies)));
        authenticated.DefaultRequestHeaders.Add("X-XSRF-TOKEN", requestToken);
        var logout = await authenticated.PostAsync("/api/auth/logout", null);
        Assert.Equal(HttpStatusCode.Redirect, logout.StatusCode);
        Assert.Contains("id_token_hint=" + LogoutToken, logout.Headers.Location!.ToString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await authenticated.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(0L, await database.Scalar("SELECT count(*) FROM public.tracknet_auth_session"));
    }

    [SessionDatabaseFact]
    public async Task ExpiryRevocationCorruptionAndCleanupFailClosed()
    {
        await using var database = await TestDatabase.Create();
        await using var app = await Start(database.Connection, new Directory());
        var store = app.Services.GetRequiredService<PostgresTicketStore>();
        var ticket = Ticket();
        ticket.Properties.StoreTokens([new AuthenticationToken { Name = "id_token", Value = LogoutToken }]);
        var key = await store.StoreAsync(ticket);
        Assert.Equal(43, key.Length);
        Assert.Equal(LogoutToken, (await store.RetrieveAsync(key))!.Properties.GetTokenValue("id_token"));
        var bytes = (byte[])(await database.Scalar("SELECT ticket FROM public.tracknet_auth_session LIMIT 1"))!;
        Assert.DoesNotContain(LogoutToken, Encoding.UTF8.GetString(bytes));
        Assert.NotEqual(key, await database.Scalar("SELECT key_hash FROM public.tracknet_auth_session LIMIT 1"));
        await store.RemoveAsync(key);
        Assert.Null(await store.RetrieveAsync(key));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.RenewAsync(key, ticket));
        Assert.Null(await store.RetrieveAsync("forged"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.StoreAsync(ticket, new CancellationToken(true)));

        var expired = await store.StoreAsync(ticket);
        await database.Execute("UPDATE public.tracknet_auth_session SET expires_at=clock_timestamp()-interval '1 second'");
        Assert.Null(await store.RetrieveAsync(expired));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.RenewAsync(expired, ticket));
        var active = await store.StoreAsync(ticket);
        Assert.Equal(1, await store.DeleteExpired(CancellationToken.None));
        Assert.NotNull(await store.RetrieveAsync(active));
        // Even a valid encrypted payload cannot be transplanted to another session ID.
        var another = await store.StoreAsync(ticket);
        await database.Execute("UPDATE public.tracknet_auth_session SET ticket=(SELECT ticket FROM public.tracknet_auth_session LIMIT 1)");
        var readable = new[] { await store.RetrieveAsync(active), await store.RetrieveAsync(another) }.Count(t => t is not null);
        Assert.Equal(1, readable);
        await database.Execute("UPDATE public.tracknet_auth_session SET ticket=decode('000102', 'hex')");
        Assert.Null(await store.RetrieveAsync(active));
        Assert.Null(await store.RetrieveAsync(another));
    }

    [SessionDatabaseFact]
    public async Task PasswordChangeRevokesServerSessionAndOldInlineCookiesAreRejected()
    {
        await using var database = await TestDatabase.Create();
        var directory = new Directory();
        await using var app = await Start(database.Connection, directory);
        using var anonymous = Client(app);
        var login = await anonymous.GetAsync("/test/login");
        var cookie = Assert.Single(login.Headers.GetValues("Set-Cookie")).Split(';')[0];
        using var authenticated = Client(app, cookie);
        Assert.Equal(HttpStatusCode.OK, (await authenticated.GetAsync("/api/auth/me")).StatusCode);
        directory.User = directory.User with { SessionVersion = "revoked" };
        Assert.Equal(HttpStatusCode.Unauthorized, (await authenticated.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(0L, await database.Scalar("SELECT count(*) FROM public.tracknet_auth_session"));
        var options = app.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(Scheme);
        using var old = Client(app, options.Cookie.Name + "=" + options.TicketDataFormat.Protect(Ticket()));
        Assert.Equal(HttpStatusCode.Unauthorized, (await old.GetAsync("/api/auth/me")).StatusCode);
    }

    // Separate env var prevents accidentally running writes against a restored production backup.
    private sealed class TestDatabase(string connection, string admin, string name) : IAsyncDisposable
    {
        public string Connection => connection;
        public static async Task<TestDatabase> Create()
        {
            var admin = Environment.GetEnvironmentVariable("TRACKNET_SESSION_TEST_CONNECTION")!;
            var name = "tracknet_session_test_" + Guid.NewGuid().ToString("N");
            await using var source = NpgsqlDataSource.Create(admin);
            await using var command = source.CreateCommand($"CREATE DATABASE {name}");
            await command.ExecuteNonQueryAsync();
            var database = new TestDatabase(new NpgsqlConnectionStringBuilder(admin) { Database = name }.ConnectionString, admin, name);
            await database.Execute("CREATE TABLE public.module(id integer PRIMARY KEY)");
            return database;
        }
        public async Task<object?> Scalar(string sql)
        {
            await using var source = NpgsqlDataSource.Create(connection);
            await using var command = source.CreateCommand(sql);
            return await command.ExecuteScalarAsync();
        }
        public async Task Execute(string sql) => await Scalar(sql);
        public async ValueTask DisposeAsync()
        {
            await using var source = NpgsqlDataSource.Create(admin);
            await using var command = source.CreateCommand($"DROP DATABASE {name} WITH (FORCE)");
            await command.ExecuteNonQueryAsync();
        }
    }
}
