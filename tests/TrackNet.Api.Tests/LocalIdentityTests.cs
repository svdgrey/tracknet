using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using TrackNet.Api.Authentication;
using TrackNet.Api.Users;
using TrackNet.Data;
using TrackNet.Data.Migrations;
using Xunit;

namespace TrackNet.Api.Tests;

[Collection("Database")]
public sealed class LocalIdentityTests
{
    private const string Password = "test-only-Password-1";
    private static MigratedPasswordHasher Hasher() => new(Options.Create(new PasswordHasherOptions()));

    [Theory]
    [InlineData("pbkdf2")]
    [InlineData("pbkdf2-sha256")]
    [InlineData("pbkdf2-sha512")]
    [InlineData("argon2")]
    public void ImportedHashesVerifyAndRequestNativeRehash(string algorithm)
    {
        var credential = Credential(algorithm);
        var imported = ImportedPassword.FromKeycloak(credential);
        var hash = MigratedPasswordHasher.Prefix + JsonSerializer.Serialize(imported);
        Assert.Equal(PasswordVerificationResult.SuccessRehashNeeded, Hasher().VerifyHashedPassword(new(), hash, Password));
        Assert.Equal(PasswordVerificationResult.Failed, Hasher().VerifyHashedPassword(new(), hash, "wrong"));
        var native = Hasher().HashPassword(new(), Password);
        Assert.Equal(PasswordVerificationResult.Success, Hasher().VerifyHashedPassword(new(), native, Password));
    }

    // Keycloak's JSON envelope stores the salt/hash in base64 and Argon2 parameters as string arrays.
    private static JsonElement Credential(string algorithm = "pbkdf2-sha256")
    {
        var salt = Convert.FromHexString("0102030405060708090A0B0C0D0E0F10");
        byte[] hash;
        var iterations = algorithm == "argon2" ? 2 : 1000;
        if (algorithm == "argon2")
        {
            var generator = new Argon2BytesGenerator();
            generator.Init(new Argon2Parameters.Builder(Argon2Parameters.Argon2id).WithVersion(Argon2Parameters.Version13)
                .WithSalt(salt).WithMemoryAsKB(1024).WithParallelism(1).WithIterations(iterations).Build());
            hash = new byte[32]; generator.GenerateBytes(System.Text.Encoding.UTF8.GetBytes(Password), hash);
        }
        else hash = Rfc2898DeriveBytes.Pbkdf2(Password, salt, iterations,
            algorithm == "pbkdf2" ? HashAlgorithmName.SHA1 : algorithm == "pbkdf2-sha512" ? HashAlgorithmName.SHA512 : HashAlgorithmName.SHA256, 32);
        return JsonSerializer.SerializeToElement(new
        {
            type = "password",
            credentialData = JsonSerializer.Serialize(new { algorithm, hashIterations = iterations,
                additionalParameters = new { type = new[] { "id" }, version = new[] { "1.3" }, memory = new[] { "1024" },
                    parallelism = new[] { "1" }, hashLength = new[] { "32" } } }),
            secretData = JsonSerializer.Serialize(new { value = Convert.ToBase64String(hash), salt = Convert.ToBase64String(salt) })
        });
    }

    private static JsonElement Export(bool enabled = true, string[]? actions = null, int id = 42) => JsonSerializer.SerializeToElement(new
    {
        realm = "tracknet", users = new[] { new { id = "old-keycloak-id", username = "driver", enabled,
            attributes = new Dictionary<string, string[]> { ["tracknet_user_id"] = [id.ToString()] },
            requiredActions = actions ?? [], credentials = new[] { Credential() } } }
    });

    private static async Task Setup(NpgsqlDataSource source)
    {
        await new DatabaseMigrator(source).ApplyAsync();
        await using var command = source.CreateCommand("""
            CREATE TABLE user_authority(id integer PRIMARY KEY,name text,user_id integer);
            INSERT INTO user_authority VALUES(1,'ROLE_USER',42);
            CREATE TABLE user_group(id integer PRIMARY KEY,name text,rights jsonb,system boolean,vehicle_pattern text);
            INSERT INTO user_group VALUES(7,'Drivers','{"map":{"view":true},"vehicles":{"view":true},"users":{}}',false,null);
            CREATE TABLE principal(id integer PRIMARY KEY,username text,password text,firstname text,lastname text,email text,
                enabled boolean,authority_id integer,group_id integer,avatar bytea);
            INSERT INTO principal VALUES(42,'driver','old-plaintext','Test','Driver','',true,1,7,null);
            CREATE TABLE vehicle_visibility(user_id integer, vehicle_id integer);
            INSERT INTO vehicle_visibility VALUES(42,5);
            """);
        await command.ExecuteNonQueryAsync();
    }

    private static WebApplication Build(NpgsqlDataSource source, bool? requireHttps = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:tracknet"] = OtherCollectorRegistrationTests.ConnectionString(source) });
        if (requireHttps.HasValue)
            builder.Configuration["Authentication:RequireHttps"] = requireHttps.Value.ToString();
        builder.AddTrackNetAuthentication();
        builder.Services.AddDbContext<TrackNetDbContext>(options => options.UseNpgsql(source));
        builder.Services.AddScoped<IIdentityUsers, LocalIdentityUsers>();
        var app = builder.Build();
        app.UseAuthentication(); app.UseAuthorization(); app.UseRateLimiter(); app.MapTrackNetAuthentication();
        return app;
    }

    [ManagementDatabaseFact]
    public Task ImportIsAtomicIdempotentAndPreservesIdsRightsAndPasswordChanges() => OtherCollectorRegistrationTests.Database(async source =>
    {
        await Setup(source);
        await using var app = Build(source);
        async Task<ImportSummary> Import(bool apply, JsonElement? document = null)
        {
            await using var scope = app.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<UserImport>().FromKeycloak(document ?? Export(), apply, default);
        }
        Assert.False((await Import(false)).Applied);
        await using (var count = source.CreateCommand("SELECT count(*) FROM tracknet_identity_user")) Assert.Equal(0L, await count.ExecuteScalarAsync());
        await Assert.ThrowsAsync<InvalidDataException>(() => Import(true, Export(actions: ["CONFIGURE_TOTP"])));
        await Assert.ThrowsAsync<InvalidDataException>(() => Import(true, Export(id: 999)));
        Assert.Equal(1, (await Import(true)).Created);
        await using (var check = source.CreateCommand("SELECT group_id FROM principal WHERE id=42")) Assert.Equal(7, await check.ExecuteScalarAsync());
        await using (var check = source.CreateCommand("SELECT vehicle_id FROM vehicle_visibility WHERE user_id=42")) Assert.Equal(5, await check.ExecuteScalarAsync());
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<LocalAccount>>();
            var account = (await users.FindByNameAsync("DRIVER"))!;
            Assert.True(await users.CheckPasswordAsync(account, Password));
            Assert.DoesNotContain(MigratedPasswordHasher.Prefix, account.PasswordHash!);
            Assert.True((await users.ChangePasswordAsync(account, Password, "changed-password-12")).Succeeded);
        }
        Assert.Equal(1, (await Import(true)).AlreadyImported);
        await using var after = app.Services.CreateAsyncScope();
        var manager = after.ServiceProvider.GetRequiredService<UserManager<LocalAccount>>();
        var changed = (await manager.FindByIdAsync("42"))!;
        Assert.True(await manager.CheckPasswordAsync(changed, "changed-password-12"));
        Assert.False(await manager.CheckPasswordAsync(changed, Password));
    });

    [ManagementDatabaseFact]
    public Task HttpDemoKeepsCsrfAndSecuresCookiesOverHttps() => OtherCollectorRegistrationTests.Database(async source =>
    {
        await Setup(source);
        await using var app = Build(source, requireHttps: false);
        await using (var scope = app.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<UserImport>().FromKeycloak(Export(), true, default);
        await app.StartAsync();
        foreach (var scheme in new[] { "http", "https" })
        {
            using var client = app.GetTestClient();
            client.BaseAddress = new Uri($"{scheme}://tracknet.test");
            var input = new LoginRequest("driver", Password);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/auth/login", input)).StatusCode);
            var csrf = await client.GetAsync("/api/auth/csrf");
            var headers = csrf.Headers.GetValues("Set-Cookie").ToArray();
            Assert.Equal(2, headers.Length);
            var cookies = headers.Select(h => h.Split(';')[0]).ToArray();
            client.DefaultRequestHeaders.Add("Cookie", string.Join("; ", cookies));
            client.DefaultRequestHeaders.Add("X-XSRF-TOKEN", Uri.UnescapeDataString(cookies.Single(c => c.StartsWith("XSRF-TOKEN="))["XSRF-TOKEN=".Length..]));
            var login = await client.PostAsJsonAsync("/api/auth/login", input);
            Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
            var session = Assert.Single(login.Headers.GetValues("Set-Cookie"));
            Assert.Contains("httponly", session.ToLowerInvariant());
            foreach (var header in headers.Append(session))
                Assert.Equal(scheme == "https", header.Contains("; secure", StringComparison.OrdinalIgnoreCase));
            client.DefaultRequestHeaders.Remove("Cookie");
            client.DefaultRequestHeaders.Add("Cookie", session.Split(';')[0]);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/me")).StatusCode);
        }
        await app.StopAsync();
    });

    [ManagementDatabaseFact]
    public Task LoginRequiresCsrfUsesSmallCookieAndLocksOutAfterFiveFailures() => OtherCollectorRegistrationTests.Database(async source =>
    {
        await Setup(source);
        await using var app = Build(source);
        await using (var scope = app.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<UserImport>().FromKeycloak(Export(), true, default);
        await app.StartAsync();
        using var client = app.GetTestClient(); client.BaseAddress = new Uri("https://tracknet.test");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest("driver", Password))).StatusCode);
        await Csrf(client);
        for (var i = 0; i < 5; i++) Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest("driver", "wrong"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest("driver", Password))).StatusCode);
        await using (var unlock = source.CreateCommand("UPDATE tracknet_identity_user SET lockout_end=now()-interval '1 minute'")) await unlock.ExecuteNonQueryAsync();
        var login = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest("driver", Password));
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        var cookie = Assert.Single(login.Headers.GetValues("Set-Cookie")).Split(';')[0];
        Assert.True(cookie.Length < 1000);
        Assert.DoesNotContain("chunks-", cookie);
        client.DefaultRequestHeaders.Remove("Cookie"); client.DefaultRequestHeaders.Add("Cookie", cookie);
        var me = await client.GetFromJsonAsync<CurrentUser>("/api/auth/me");
        Assert.Equal(42, me!.Id); Assert.Equal(7, me.GroupId); Assert.True(me.Rights.GetProperty("map").GetProperty("view").GetBoolean());
        await using (var disable = source.CreateCommand("UPDATE principal SET enabled=false WHERE id=42")) await disable.ExecuteNonQueryAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me")).StatusCode);
        await app.StopAsync();
    });

    [ManagementDatabaseFact]
    public Task LegacyImportHashesPlaintextAndNeverEnablesDisabledUsers() => OtherCollectorRegistrationTests.Database(async source =>
    {
        await Setup(source);
        await using (var disable = source.CreateCommand("UPDATE principal SET enabled=false WHERE id=42")) await disable.ExecuteNonQueryAsync();
        await using var app = Build(source);
        await using (var preview = app.Services.CreateAsyncScope())
            Assert.Equal(1, (await preview.ServiceProvider.GetRequiredService<UserImport>().FromLegacy(false, default)).Created);
        await using (var check = source.CreateCommand("SELECT password FROM principal WHERE id=42")) Assert.Equal("old-plaintext", await check.ExecuteScalarAsync());
        await using (var apply = app.Services.CreateAsyncScope())
            Assert.Equal(1, (await apply.ServiceProvider.GetRequiredService<UserImport>().FromLegacy(true, default)).Created);
        await using var scope = app.Services.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<LocalAccount>>();
        Assert.True(await manager.CheckPasswordAsync((await manager.FindByIdAsync("42"))!, "old-plaintext"));
        Assert.Null(await scope.ServiceProvider.GetRequiredService<LocalLogin>().Authenticate(new("driver", "old-plaintext"), default));
        await using (var check = source.CreateCommand("SELECT password FROM principal WHERE id=42")) Assert.StartsWith("!identity:", (string)(await check.ExecuteScalarAsync())!);
    });

    [ManagementDatabaseFact]
    public Task FailedImportRollsBackEarlierChangesAndDisabledKeycloakAccountStaysDisabled() => OtherCollectorRegistrationTests.Database(async source =>
    {
        await Setup(source);
        await using var app = Build(source);
        var valid = Export(enabled: false).GetProperty("users")[0];
        var duplicate = JsonSerializer.SerializeToElement(new { realm = "tracknet", users = new[] { valid, valid } });
        await using (var scope = app.Services.CreateAsyncScope())
            await Assert.ThrowsAsync<InvalidDataException>(() => scope.ServiceProvider.GetRequiredService<UserImport>().FromKeycloak(duplicate, true, default));
        await using (var check = source.CreateCommand("SELECT password FROM principal WHERE id=42 AND enabled")) Assert.Equal("old-plaintext", await check.ExecuteScalarAsync());
        await using (var check = source.CreateCommand("SELECT count(*) FROM tracknet_identity_user")) Assert.Equal(0L, await check.ExecuteScalarAsync());
        await using (var scope = app.Services.CreateAsyncScope())
            Assert.Equal(1, (await scope.ServiceProvider.GetRequiredService<UserImport>().FromKeycloak(Export(enabled: false), true, default)).Disabled);
        await using (var check = source.CreateCommand("SELECT enabled FROM principal WHERE id=42")) Assert.Equal(false, await check.ExecuteScalarAsync());
    });

    private static async Task Csrf(HttpClient client)
    {
        var response = await client.GetAsync("/api/auth/csrf");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var cookies = response.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0]).ToArray();
        client.DefaultRequestHeaders.Add("Cookie", string.Join("; ", cookies));
        client.DefaultRequestHeaders.Add("X-XSRF-TOKEN", Uri.UnescapeDataString(cookies.Single(c => c.StartsWith("XSRF-TOKEN="))["XSRF-TOKEN=".Length..]));
    }
}
