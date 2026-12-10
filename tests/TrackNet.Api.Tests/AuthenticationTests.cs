using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using TrackNet.Api.Authentication;
using Xunit;
using TrackNet.Api.SavedRoutes;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using TrackNet.Data;

namespace TrackNet.Api.Tests;

[Collection("Database")]
public sealed class AuthenticationTests
{
    [ManagementDatabaseFact]
    public async Task VehicleWindowEndpointsCheckVisibilityAndRevokeRightsAfterGeocoding()
    {
        var connection=Environment.GetEnvironmentVariable("TRACKNET_TEST_CONNECTION");
        await using var db=new TrackNetDbContext(new DbContextOptionsBuilder<TrackNetDbContext>().UseNpgsql(connection).Options);
        var actor=await db.Principals.Where(p=>p.Enabled && p.Group!=null && p.Group.System).Select(p=>p.Id).FirstAsync();
        var vehicle=await db.Vehicles.Where(v=>v.Latitude!=null && v.Longitude!=null && v.ImageViewId==null).Select(v=>v.Id).FirstAsync();
        var directory=new Directory();
        directory.User=directory.User! with {Id=actor,Rights=JsonSerializer.Deserialize<JsonElement>("{\"map\":{\"view\":true},\"vehicles\":{},\"users\":{}}")};
        var revoke=false;var calls=0;
        using var upstream=new HttpClient(new RoutingHandler(()=>{calls++;if(revoke)directory.User=directory.User! with {Rights=JsonSerializer.Deserialize<JsonElement>("{\"map\":{},\"vehicles\":{},\"users\":{}}")};},"{\"display_name\":\"Test address\"}"));
        var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> { ["Geocoding:BaseUrl"]="http://nominatim.test" }).Build();
        await using var factory=Create(directory).WithWebHostBuilder(b=>{
            b.ConfigureAppConfiguration((_,c)=>c.AddInMemoryCollection(new Dictionary<string,string?> { ["ConnectionStrings:tracknet"]=connection }));
            b.ConfigureServices(s=>s.AddScoped(_=>new NominatimClient(upstream,config)));
        });
        using var client=Client(factory,id:actor.ToString());
        Assert.Equal(HttpStatusCode.NotFound,(await client.GetAsync("/api/monitoring/vehicles/2147483647/address")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,(await client.GetAsync("/api/monitoring/vehicles/2147483647/photo")).StatusCode);Assert.Equal(0,calls);
        Assert.Equal(HttpStatusCode.NoContent,(await client.GetAsync($"/api/monitoring/vehicles/{vehicle}/photo")).StatusCode);
        var address=await client.GetAsync($"/api/monitoring/vehicles/{vehicle}/address");Assert.Equal(HttpStatusCode.OK,address.StatusCode);Assert.Contains("Test address",await address.Content.ReadAsStringAsync());Assert.True(address.Headers.CacheControl!.NoStore);
        revoke=true;Assert.Equal(HttpStatusCode.Forbidden,(await client.GetAsync($"/api/monitoring/vehicles/{vehicle}/address")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,(await client.GetAsync($"/api/monitoring/vehicles/{vehicle}/photo")).StatusCode);
    }
    [ManagementDatabaseFact]
    public async Task HistoryAddressesUseStoredPositionsAndRecheckAccess()
    {
        var connection=Environment.GetEnvironmentVariable("TRACKNET_TEST_CONNECTION");
        await using var db=new TrackNetDbContext(new DbContextOptionsBuilder<TrackNetDbContext>().UseNpgsql(connection).Options);
        var actor=await db.Principals.Where(p=>p.Enabled && p.Group!=null && p.Group.System).Select(p=>p.Id).FirstAsync();
        var entity=new TrackNet.Data.Entities.Vehicle {Name="history-address-"+Guid.NewGuid().ToString("N"),ImageId=1};
        db.Add(entity);await db.SaveChangesAsync();var vehicle=entity.Id;
        try {
        await db.Database.ExecuteSqlAsync($"INSERT INTO public.position(time,mobile_id,state,latitude,longitude,speed,distance,digital_im,digital_is,digital_os,analog_is1,analog_is2,analog_is3) VALUES ('2001-12-15'::timestamp,{vehicle},0,50,30,20,100,0,0,0,0,0,0)");
        var directory=new Directory();
        directory.User=directory.User! with {Id=actor,Rights=JsonSerializer.Deserialize<JsonElement>("{\"map\":{\"view\":true},\"vehicles\":{},\"users\":{}}")};
        var revoke=false;var calls=0;
        using var upstream=new HttpClient(new RoutingHandler(()=>{calls++;if(revoke)directory.User=directory.User! with {Rights=JsonSerializer.Deserialize<JsonElement>("{\"map\":{},\"vehicles\":{},\"users\":{}}")};},"{\"display_name\":\"Test address\"}"));
        var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> { ["Geocoding:BaseUrl"]="http://nominatim.test" }).Build();
        await using var factory=Create(directory).WithWebHostBuilder(b=>{
            b.ConfigureAppConfiguration((_,c)=>c.AddInMemoryCollection(new Dictionary<string,string?> { ["ConnectionStrings:tracknet"]=connection }));
            b.ConfigureServices(s=>s.AddScoped(_=>new NominatimClient(upstream,config)));
        });
        using var client=Client(factory,id:actor.ToString());
        var path=$"/api/monitoring/vehicles/{vehicle}/history/address?time=";
        Assert.Equal(HttpStatusCode.NotFound,(await client.GetAsync("/api/monitoring/vehicles/2147483647/history/address?time=2001-12-15T00:00:00")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,(await client.GetAsync(path+"2001-12-15T00:00:00Z")).StatusCode);
        var missing=await client.GetAsync(path+"2001-12-15T00:00:01");Assert.Equal(HttpStatusCode.OK,missing.StatusCode);Assert.Contains("null",await missing.Content.ReadAsStringAsync());Assert.Equal(0,calls);
        var address=await client.GetAsync(path+"2001-12-15T00:00:00");Assert.Equal(HttpStatusCode.OK,address.StatusCode);Assert.Contains("Test address",await address.Content.ReadAsStringAsync());Assert.True(address.Headers.CacheControl!.NoStore);Assert.Equal(1,calls);
        revoke=true;Assert.Equal(HttpStatusCode.Forbidden,(await client.GetAsync(path+"2001-12-15T00:00:00")).StatusCode);
        } finally {
            await db.Database.ExecuteSqlAsync($"DELETE FROM public.position WHERE mobile_id={vehicle}");
            await db.Vehicles.Where(v=>v.Id==vehicle).ExecuteDeleteAsync();
        }
    }
    private sealed class RoutingHandler(Action sent, string response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            sent();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response) });
        }
    }
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task MapServicesRequireViewAndCsrfAndRecheckRightsAfterRequest(bool geocoding, bool geometry)
    {
        var directory = new Directory();
        var allowed = JsonSerializer.Deserialize<JsonElement>("{\"map\":{\"view\":true},\"vehicles\":{},\"users\":{}}");
        var denied = JsonSerializer.Deserialize<JsonElement>("{\"map\":{},\"vehicles\":{},\"users\":{}}");
        directory.User = directory.User! with { Rights = allowed };
        var revoke = false; var calls = 0;
        using var upstream = new HttpClient(new RoutingHandler(() => { calls++; if (revoke) directory.User = directory.User! with { Rights = denied }; }, geocoding ? NominatimTests.Response : OsrmTests.Response));
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Routing:BaseUrl"] = "http://osrm.test", ["Geocoding:BaseUrl"] = "http://nominatim.test" }).Build();
        await using var factory = Create(directory).WithWebHostBuilder(b => b.ConfigureServices(s => { s.AddScoped(_ => new OsrmClient(upstream, config)); s.AddScoped(_ => new NominatimClient(upstream, config)); }));
        using var client = Client(factory);
        object input = geocoding ? new AddressQuery("Київ", geometry) : new RoadRequest([new(50.45, 30.52), new(50.46, 30.53)]);
        var path = geocoding ? "/api/geocoding/search" : "/api/routing/route";
        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(path, input)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(path, input)).StatusCode);
        Assert.Equal(0, calls);
        var csrf = await client.GetAsync("/api/auth/csrf");
        var cookies = csrf.Headers.GetValues("Set-Cookie").Select(v => v.Split(';')[0]).ToArray();
        client.DefaultRequestHeaders.Add("Cookie", string.Join("; ", cookies));
        client.DefaultRequestHeaders.Add("X-XSRF-TOKEN", Uri.UnescapeDataString(cookies.Single(c => c.StartsWith("XSRF-TOKEN=")).Substring("XSRF-TOKEN=".Length)));
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(path, input)).StatusCode);
        revoke = true;
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(path, input)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(path, input)).StatusCode);
        Assert.Equal(2, calls);
    }
    [Fact]
    public async Task OidcUsesCodePkceAndSecureProductionCookies()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Authentication:Authority"] = "https://identity.example.test/realms/tracknet",
            ["Authentication:PublicOrigin"] = "https://tracknet.example.test",
            ["Authentication:ClientSecret"] = "test-only-secret"
        });
        builder.AddTrackNetAuthentication();
        await using var services = builder.Services.BuildServiceProvider();
        var oidc = services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(AuthenticationExtensions.OidcScheme);
        Assert.Equal("code", oidc.ResponseType);
        Assert.True(oidc.UsePkce);
        Assert.True(oidc.RequireHttpsMetadata);
        Assert.True(oidc.TokenValidationParameters.ValidateIssuer);
        var cookie = services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(AuthenticationExtensions.CookieScheme);
        Assert.True(cookie.Cookie.HttpOnly);
        Assert.IsType<PostgresTicketStore>(cookie.SessionStore);
        Assert.False(cookie.SlidingExpiration);
        Assert.Equal(TimeSpan.FromHours(8), cookie.ExpireTimeSpan);
        Assert.Equal(Microsoft.AspNetCore.Http.CookieSecurePolicy.Always, cookie.Cookie.SecurePolicy);
    }

    [Fact]
    public async Task OidcCookieKeepsLogoutHintWithoutUnusedProviderTokens()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Authentication:Authority"] = "https://identity.example.test/realms/tracknet",
            ["Authentication:PublicOrigin"] = "https://tracknet.example.test"
        });
        builder.AddTrackNetAuthentication();
        await using var services = builder.Services.BuildServiceProvider();
        var oidc = services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(AuthenticationExtensions.OidcScheme);
        var cookie = services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(AuthenticationExtensions.CookieScheme);
        var properties = new AuthenticationProperties { ExpiresUtc = DateTimeOffset.UtcNow.AddHours(8) };
        properties.StoreTokens([
            new() { Name = "id_token", Value = "test-logout-hint" },
            new() { Name = "access_token", Value = new string('a', 5000) },
            new() { Name = "refresh_token", Value = new string('r', 1000) },
            new() { Name = "token_type", Value = "Bearer" },
            new() { Name = "expires_at", Value = "2026-12-09T12:00:00Z" }
        ]);
        var principal = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(AuthenticationExtensions.UserIdClaim, "42"), new Claim("sub", "test-subject")
        ], AuthenticationExtensions.CookieScheme));
        var ticket = new AuthenticationTicket(principal, properties, AuthenticationExtensions.CookieScheme);
        var originalSize = cookie.TicketDataFormat.Protect(ticket).Length;
        var context = new TicketReceivedContext(new Microsoft.AspNetCore.Http.DefaultHttpContext(),
            new AuthenticationScheme(AuthenticationExtensions.OidcScheme, null, typeof(OpenIdConnectHandler)), oidc, ticket);

        await oidc.Events.TicketReceived(context);

        var protectedTicket = cookie.TicketDataFormat.Protect(ticket);
        var restored = cookie.TicketDataFormat.Unprotect(protectedTicket)!;
        Assert.Equal("test-logout-hint", restored.Properties.GetTokenValue("id_token"));
        Assert.Single(restored.Properties.GetTokens());
        Assert.Equal("42", restored.Principal.FindFirstValue(AuthenticationExtensions.UserIdClaim));
        Assert.Equal(properties.ExpiresUtc, restored.Properties.ExpiresUtc);
        Assert.True(protectedTicket.Length < originalSize / 2);
    }

    [Fact]
    public async Task FuelCalibrationWriteRequiresCsrfEvenForEditors()
    {
        var directory = new Directory();
        directory.User = directory.User! with { Rights = JsonSerializer.Deserialize<JsonElement>("{\"map\":{\"view\":true},\"vehicles\":{\"view\":true,\"edit\":true},\"users\":{}}") };
        // Supply the endpoint's DbContext without configuring a live database:
        // startup migrations must not be bypassed for real configured connections.
        await using var factory = Create(directory).WithWebHostBuilder(b => b.ConfigureServices(services =>
            services.AddScoped(_ => new TrackNetDbContext(new DbContextOptionsBuilder<TrackNetDbContext>()
                .UseNpgsql("Host=127.0.0.1;Port=1;Database=unused;Username=test").Options))));
        using var client = Client(factory);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/vehicles/1/fuel-calibration", new { version="none", curves=Array.Empty<object>() })).StatusCode);
    }

    private sealed class Directory : IUserDirectory
    {
        public CurrentUser? User { get; set; } = new(42, "test-user", "Test", "User", "ROLE_USER", 1,
            JsonSerializer.Deserialize<JsonElement>("{\"map\":{\"view\":true}}"));
        public Task<CurrentUser?> FindEnabledAsync(int id, CancellationToken ct) => Task.FromResult(id == User?.Id ? User : null);
    }

    private static WebApplicationFactory<Program> Create(Directory directory) => new WebApplicationFactory<Program>()
        .WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IUserDirectory>();
            services.AddSingleton<IUserDirectory>(directory);
            services.RemoveAll<ITicketStore>();
            services.AddSingleton<ITicketStore, TestTicketStore>();
            services.RemoveAll<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>();
            services.AddSingleton<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(
                new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider());
            foreach (var registration in services.Where(s => s.ImplementationType == typeof(SessionCleanup)).ToArray())
                services.Remove(registration);
        }));

    private static HttpClient Client(WebApplicationFactory<Program> factory, DateTimeOffset? expires = null, string id = "42")
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        var options = factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(AuthenticationExtensions.CookieScheme);
        var identity = new ClaimsIdentity([new Claim(AuthenticationExtensions.UserIdClaim, id), new Claim("sub", "provider-subject")], AuthenticationExtensions.CookieScheme);
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), new AuthenticationProperties
        { IssuedUtc = DateTimeOffset.UtcNow.AddMinutes(-2), ExpiresUtc = expires ?? DateTimeOffset.UtcNow.AddMinutes(10) }, AuthenticationExtensions.CookieScheme);
        var key = options.SessionStore!.StoreAsync(ticket).GetAwaiter().GetResult();
        var reference = new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("Microsoft.AspNetCore.Authentication.Cookies-SessionId", key)], AuthenticationExtensions.CookieScheme)),
            AuthenticationExtensions.CookieScheme);
        client.DefaultRequestHeaders.Add("Cookie", "tracknet-session=" + options.TicketDataFormat.Protect(reference));
        return client;
    }

    [Theory]
    [InlineData("/api/auth/me")]
    [InlineData("/api/system")]
    [InlineData("/api/auth/csrf")]
    [InlineData("/api/vehicles")]
    [InlineData("/api/vehicles/1")]
    [InlineData("/api/vehicle-groups")]
    [InlineData("/api/vehicle-groups/1/vehicles")]
    [InlineData("/api/vehicles/1/edit")]
    [InlineData("/api/vehicle-groups/1/edit")]
    [InlineData("/api/vehicles/1/photo")]
    [InlineData("/api/vehicles/1/deletion")]
    [InlineData("/api/vehicle-groups/1/deletion")]
    [InlineData("/api/modules")]
    [InlineData("/api/modules/0/edit")]
    [InlineData("/api/modules/1/deletion")]
    [InlineData("/api/monitoring")]
    [InlineData("/api/monitoring/vehicles/1/sensors")]
    [InlineData("/api/monitoring/vehicles/1/address")]
    [InlineData("/api/monitoring/vehicles/1/history/address?time=2001-12-15T00:00:00")]
    [InlineData("/api/monitoring/vehicles/1/photo")]
    [InlineData("/api/monitoring/vehicles/1/fuel-history?from=2001-12-15&to=2001-12-15")]
    [InlineData("/api/vehicles/1/fuel-calibration")]
    [InlineData("/api/report-jobs")]
    [InlineData("/api/report-jobs/00000000-0000-0000-0000-000000000001")]
    [InlineData("/api/report-jobs/00000000-0000-0000-0000-000000000001/file")]
    [InlineData("/api/reports/module-state?at=2001-12-15T12:00&vehicles=1")]
    [InlineData("/api/reports/module-state?at=2001-12-15T12:00&vehicles=1&format=xlsx")]
    [InlineData("/api/reports/geozone-stops?from=2001-12-15&to=2001-12-15&vehicles=1&zones=2")]
    [InlineData("/api/reports/geozone-stops?from=2001-12-15&to=2001-12-15&vehicles=1&zones=2&format=xlsx")]
    [InlineData("/api/reports/trips?from=2001-12-15&to=2001-12-15&vehicles=1")]
    [InlineData("/api/reports/trips?from=2001-12-15&to=2001-12-15&vehicles=1&format=xlsx")]
    [InlineData("/api/reports/geozones?from=2001-12-15&to=2001-12-15&vehicles=1&zones=2")]
    [InlineData("/api/reports/geozones?from=2001-12-15&to=2001-12-15&vehicles=1&zones=2&format=xlsx")]
    [InlineData("/api/monitoring/vehicles/1/geozone-history?from=2024-01-01&to=2024-01-01")]
    [InlineData("/api/monitoring/config")]
    [InlineData("/api/geozones")]
    [InlineData("/api/saved-routes")]
    [InlineData("/api/saved-routes/1")]
    [InlineData("/api/geozones/1")]
    [InlineData("/api/monitoring/vehicles/1/history?from=2024-01-01&to=2024-01-01")]
    public async Task AnonymousRequestsGet401NotHtmlRedirect(string path)
    {
        await using var factory = Create(new Directory());
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task SessionReturnsCurrentDatabaseRightsButNoSecrets()
    {
        var directory = new Directory();
        await using var factory = Create(directory);
        using var client = Client(factory);
        var body = await client.GetStringAsync("/api/auth/me");
        using var json = JsonDocument.Parse(body);
        Assert.Equal(42, json.RootElement.GetProperty("id").GetInt32());
        Assert.False(json.RootElement.TryGetProperty("password", out _));
        Assert.False(json.RootElement.TryGetProperty("access_token", out _));
        directory.User = directory.User! with { Role = "ROLE_ADMIN" };
        using var updated = JsonDocument.Parse(await client.GetStringAsync("/api/auth/me"));
        Assert.Equal("ROLE_ADMIN", updated.RootElement.GetProperty("role").GetString());
        directory.User = null;
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task ExpiredUnlinkedAndForgedSessionsAreRejected()
    {
        await using var factory = Create(new Directory());
        using var expired = Client(factory, DateTimeOffset.UtcNow.AddMinutes(-1));
        using var unlinked = Client(factory, id: "999");
        using var forged = factory.CreateClient();
        forged.DefaultRequestHeaders.Add("Cookie", "tracknet-session=forged");
        foreach (var client in new[] { expired, unlinked, forged })
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task AdminRoleWithoutVehicleViewRightCannotReadTransport()
    {
        var directory = new Directory();
        directory.User = directory.User! with { Role = "ROLE_ADMIN" };
        await using var factory = Create(directory);
        using var client = Client(factory);
        foreach (var path in new[] { "/api/vehicles", "/api/vehicles/1", "/api/vehicle-groups", "/api/vehicle-groups/1/vehicles", "/api/modules" })
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task VehicleViewPermissionDoesNotAllowEditing()
    {
        var directory = new Directory();
        directory.User = directory.User! with { Rights = JsonSerializer.Deserialize<JsonElement>("{\"map\":{},\"vehicles\":{\"view\":true},\"users\":{}}") };
        await using var factory = Create(directory);
        using var client = Client(factory);
        foreach (var path in new[] { "/api/vehicles/1", "/api/vehicle-groups/1", "/api/modules/0", "/api/modules/1" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(path + "/edit")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsync(path, new StringContent("{}", System.Text.Encoding.UTF8, "application/json"))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(path + "/deletion")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.DeleteAsync(path)).StatusCode);
        }
    }

    [Fact]
    public async Task MonitoringUsesMapPermissionIndependentlyFromVehicleManagement()
    {
        var directory = new Directory();
        directory.User = directory.User! with { Rights = JsonSerializer.Deserialize<JsonElement>("{\"map\":{\"view\":true},\"vehicles\":{},\"users\":{}}") };
        await using var factory = Create(directory);
        using var client = Client(factory);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/monitoring/config")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/vehicles")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/vehicles/1/fuel-calibration")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync("/api/vehicles/1/fuel-calibration", new {version="none",curves=Array.Empty<object>()})).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsync("/api/geozones/0", new StringContent("{}", System.Text.Encoding.UTF8, "application/json"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.DeleteAsync("/api/geozones/1")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsync("/api/saved-routes/0", new StringContent("{}", System.Text.Encoding.UTF8, "application/json"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.DeleteAsync("/api/saved-routes/1")).StatusCode);
        directory.User = directory.User with { Role = "ROLE_ADMIN", Rights = JsonSerializer.Deserialize<JsonElement>("{\"map\":{},\"vehicles\":{\"view\":true},\"users\":{}}") };
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/monitoring")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/monitoring/vehicles/1/sensors")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/monitoring/vehicles/1/address")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/monitoring/vehicles/1/photo")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/monitoring/vehicles/1/fuel-history?from=2001-12-15&to=2001-12-15")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/monitoring/vehicles/1/geozone-history?from=2024-01-01&to=2024-01-01")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/monitoring/config")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/geozones")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/saved-routes")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/monitoring/vehicles/1/history?from=2024-01-01&to=2024-01-01")).StatusCode);
    }

    [Fact]
    public async Task ChangedSessionVersionRevokesAnExistingCookie()
    {
        var directory = new Directory();
        await using var factory = Create(directory);
        using var client = Client(factory);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/me")).StatusCode);
        directory.User = directory.User! with { SessionVersion = "changed-by-management" };
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task LogoutWithoutAntiforgeryTokenIsRejected()
    {
        await using var factory = Create(new Directory());
        using var client = Client(factory);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/api/auth/logout", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/me")).StatusCode);
    }
}
