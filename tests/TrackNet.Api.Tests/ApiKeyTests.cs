using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using TrackNet.Api.Authentication;
using Xunit;

namespace TrackNet.Api.Tests;

public sealed class ApiKeyTests
{
    [Fact]
    public void LegacyGroupsPreserveAccessAndExplicitDenialsOverrideLegacyGrants()
    {
        const string old = """{"map":{"view":true,"edit":true},"vehicles":{"view":true,"edit":true},"users":{}}""";
        var regular = Users.UserRights.Parse(old);
        Assert.True(regular.Reports.Edit && regular.Geozones.Edit && regular.Routes.Edit && regular.Modules.View);
        Assert.False(regular.Modules.Edit);
        Assert.True(Users.UserRights.Parse(old, true).Modules.Edit);
        var restricted = regular with { Reports = new(), Geozones = new(), Routes = new(), Modules = new() };
        var json = System.Text.Json.JsonSerializer.Serialize(restricted, Users.UserRights.JsonOptions);
        Assert.Equal(restricted, Users.UserRights.Parse(json, true));
        Assert.False(restricted.Contains(regular));
    }

    [SessionDatabaseFact]
    public async Task KeysUseIndependentPermissionsAndNeverFallBackToCookies()
    {
        await using var db = await ServerSessionTests.TestDatabase.Create();
        await db.Execute("""
            CREATE TABLE vehicle_group(id integer PRIMARY KEY, name text);
            CREATE TABLE mobile(id integer, module_id integer);
            CREATE TABLE vehicle(name text, PRIMARY KEY(id)) INHERITS (mobile);
            ALTER TABLE module ADD COLUMN serial_no text, ADD COLUMN imei text, ADD COLUMN version text,
                ADD COLUMN switch_time timestamp, ADD COLUMN update_time timestamp;
            INSERT INTO module(id, serial_no) VALUES (31, 'GPS-31'), (32, 'GPS-32');
            CREATE TABLE position(mobile_id integer);
            INSERT INTO position VALUES(21);
            CREATE TABLE vehicle_group_link(group_id integer, vehicle_id integer);
            INSERT INTO vehicle_group VALUES (11,'A'), (12,'B');
            INSERT INTO vehicle(id, name, module_id) VALUES (21,'Visible',31), (22,'Hidden',32);
            INSERT INTO vehicle_group_link VALUES (11,21), (12,22);
            CREATE TABLE user_authority(id integer PRIMARY KEY, name text);
            CREATE TABLE user_group(id integer PRIMARY KEY, system boolean, rights text);
            CREATE TABLE principal(id integer PRIMARY KEY, username text, firstname text, lastname text,
                password text, enabled boolean, authority_id integer, group_id integer);
            INSERT INTO user_authority VALUES(1, 'ROLE_USER');
            INSERT INTO user_group VALUES(1,true,'{"users":{"view":true,"edit":true,"delete":true},"vehicles":{},"modules":{"view":true,"delete":true},"map":{"view":true}}'),
                                        (2,false,'{"users":{},"vehicles":{},"map":{"view":true}}');
            INSERT INTO principal VALUES(1,'admin','Local','Admin','stamp',true,1,1),
                                        (2,'owner','Local','Owner','stamp',true,1,2);
            """);
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            b.UseSetting("ConnectionStrings:tracknet", db.Connection));
        using var session = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        using var anonymous = factory.CreateClient();
        using (var scope = factory.Services.CreateScope())
        {
            var identity = scope.ServiceProvider.GetRequiredService<IdentityDatabase>();
            foreach (var (id, name) in new[] { (1, "admin"), (2, "owner") })
            {
                var user = new LocalAccount { Id = id, Username = name, NormalizedUsername = name.ToUpperInvariant() };
                user.PasswordHash = new PasswordHasher<LocalAccount>().HashPassword(user, "SamplePassword123");
                identity.Accounts.Add(user);
            }
            await identity.SaveChangesAsync();
        }

        async Task Csrf()
        {
            var result = await session.GetAsync("/api/auth/csrf");
            var cookie = result.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("XSRF-TOKEN="));
            session.DefaultRequestHeaders.Remove("X-XSRF-TOKEN");
            session.DefaultRequestHeaders.Add("X-XSRF-TOKEN", cookie.Split(';')[0].Split('=')[1]);
        }
        const string keys = "/api/management/api-keys";
        Assert.Equal(HttpStatusCode.OK, (await session.GetAsync("/api/docs/")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await session.GetAsync("/api/monitoring/config")).StatusCode);
        await Csrf();
        (await session.PostAsJsonAsync("/api/auth/login", new LoginRequest("admin", "SamplePassword123"))).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.OK, (await session.GetAsync("/api/monitoring/config")).StatusCode);
        var rights = Users.UserRights.Empty with { Map = new(true) };
        var input = new CreateApiKey("Test", 1, rights, []);
        Assert.Equal(HttpStatusCode.BadRequest, (await session.PostAsJsonAsync(keys, input)).StatusCode);
        await Csrf();
        async Task<IssuedApiKey> Issue(bool readOnly)
        {
            var result = await session.PostAsJsonAsync(keys, input with { ReadOnly = readOnly });
            return (await result.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<IssuedApiKey>())!;
        }
        var elevated = input with { Rights = rights with { Users = new(true) } };
        Assert.Equal(HttpStatusCode.Forbidden, (await session.PostAsJsonAsync(keys, elevated)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await session.PostAsJsonAsync(keys,
            input with { Rights = rights with { Modules = new(true, true) } })).StatusCode);
        var first = await Issue(true);
        var second = await Issue(false);
        Assert.DoesNotContain(first.Secret, await session.GetStringAsync(keys));
        session.DefaultRequestHeaders.Add("X-API-Key", "invalid");
        Assert.Equal(HttpStatusCode.Unauthorized, (await session.GetAsync("/api/auth/me")).StatusCode);
        session.DefaultRequestHeaders.Remove("X-API-Key");
        anonymous.DefaultRequestHeaders.Add("X-API-Key", first.Secret);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/api/monitoring/config")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync("/api/monitoring/tiles/0/0/0.png")).StatusCode);
        var profile = (await anonymous.GetFromJsonAsync<CurrentUser>("/api/auth/me"))!;
        Assert.True(profile.Id < 0);
        Assert.Null(profile.GroupId);
        Assert.Equal("api:Test", profile.Username);
        Assert.Equal(HttpStatusCode.Forbidden, (await anonymous.GetAsync(keys)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await anonymous.PostAsJsonAsync("/api/geocoding/search", new { query = "" })).StatusCode);
        Assert.NotNull((await session.GetFromJsonAsync<ApiKeyInfo[]>(keys))!.Single(k => k.Id == first.Key.Id).LastUsedAt);
        (await session.DeleteAsync($"{keys}/{first.Key.Id}")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/auth/me")).StatusCode);
        anonymous.DefaultRequestHeaders.Remove("X-API-Key");
        anonymous.DefaultRequestHeaders.Add("X-API-Key", second.Secret);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/api/monitoring/config")).StatusCode);
        await db.Execute("UPDATE user_group SET rights='{}' WHERE id=2; DELETE FROM principal WHERE id=2");
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/api/monitoring/config")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await anonymous.GetAsync("/api/geozones")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await anonymous.GetAsync("/api/saved-routes")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await anonymous.GetAsync("/api/modules")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await anonymous.GetAsync("/api/report-jobs")).StatusCode);
        var edit = new EditApiKey("Reports", Users.UserRights.Empty with { Reports = new(true) }, [11], false);
        (await session.PutAsJsonAsync($"{keys}/{second.Key.Id}", edit)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/api/report-jobs")).StatusCode);
        var options = await anonymous.GetStringAsync("/api/report-jobs/options");
        Assert.Contains("Visible", options);
        Assert.DoesNotContain("Hidden", options);
        (await session.PutAsJsonAsync($"{keys}/{second.Key.Id}", edit with { VehicleGroupIds = [] })).EnsureSuccessStatusCode();
        Assert.DoesNotContain("Visible", await anonymous.GetStringAsync("/api/report-jobs/options"));
        Assert.Equal(HttpStatusCode.Forbidden, (await anonymous.PostAsJsonAsync("/api/report-jobs", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await anonymous.GetAsync("/api/monitoring/config")).StatusCode);
        var moduleEdit = edit with { Rights = Users.UserRights.Empty with { Modules = new(true) } };
        var keyPath = $"{keys}/{second.Key.Id}";
        (await session.PutAsJsonAsync(keyPath, moduleEdit)).EnsureSuccessStatusCode();
        const string module = "/api/modules/31";
        Assert.Equal(HttpStatusCode.Forbidden, (await anonymous.GetAsync(module + "/deletion")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await anonymous.DeleteAsync(module)).StatusCode);
        moduleEdit = moduleEdit with { Rights = Users.UserRights.Empty with { Modules = new(true, false, true) } };
        (await session.PutAsJsonAsync(keyPath, moduleEdit)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync("/api/modules/32/deletion")).StatusCode);
        var preview = await anonymous.GetFromJsonAsync<System.Text.Json.JsonElement>(module + "/deletion");
        anonymous.DefaultRequestHeaders.TryAddWithoutValidation("If-Match", preview.GetProperty("version").GetString());
        await db.Execute("UPDATE vehicle SET module_id=31 WHERE id=22");
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.DeleteAsync(module)).StatusCode);
        await db.Execute("UPDATE vehicle SET module_id=32 WHERE id=22");
        Assert.Equal(HttpStatusCode.NoContent, (await anonymous.DeleteAsync(module)).StatusCode);
        Assert.Equal(true, await db.Scalar("SELECT NOT EXISTS(SELECT FROM module WHERE id=31) AND EXISTS(SELECT FROM vehicle WHERE id=21 AND module_id IS NULL) AND EXISTS(SELECT FROM position WHERE mobile_id=21)"));
        await db.Execute("UPDATE tracknet_integration_key SET created_at=now()-interval '2 days',expires_at=now()-interval '1 day'");
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/auth/me")).StatusCode);
    }
}
