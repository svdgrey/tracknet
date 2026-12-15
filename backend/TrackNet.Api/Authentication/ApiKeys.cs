using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TrackNet.Api.Users;
using TrackNet.Data;

namespace TrackNet.Api.Authentication;

public sealed record CreateApiKey(string Name, int ValidDays, UserRights Rights, int[] VehicleGroupIds, bool ReadOnly = true);
public sealed record EditApiKey(string Name, UserRights Rights, int[] VehicleGroupIds, bool ReadOnly);
public sealed record ApiKeyInfo(Guid Id, string Name, bool ReadOnly, DateTime CreatedAt, DateTime ExpiresAt,
    DateTime? LastUsedAt, DateTime? RevokedAt, UserRights Rights, int[] VehicleGroupIds);
public sealed record IssuedApiKey(ApiKeyInfo Key, string Secret);
internal sealed record KeyAccess(Guid Id, int ActorId, bool ReadOnly, int Revision);

internal sealed class ApiKeys(TrackNetDbContext db)
{
    private sealed record KeyRow(Guid Id, string Name, bool ReadOnly, DateTime CreatedAt, DateTime ExpiresAt,
        DateTime? LastUsedAt, DateTime? RevokedAt, string Rights, int[] VehicleGroupIds);
    private sealed record Profile(string Name, string Rights, int Revision);

    internal static async Task<CurrentUser?> Resolve(TrackNetDbContext db, int actor, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<Profile>($"""
            SELECT name AS "Name", rights AS "Rights", revision AS "Revision"
            FROM public.tracknet_integration_key WHERE actor_id = {actor} AND revoked_at IS NULL AND expires_at > now()
            """).SingleOrDefaultAsync(ct);
        return row == null ? null : new CurrentUser(actor, "api:" + row.Name, "", "", "API_KEY", null,
            System.Text.Json.JsonSerializer.SerializeToElement(UserRights.Parse(row.Rights), UserRights.JsonOptions))
            { SessionVersion = row.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture) };
    }

    private const string Prefix = "tn_live_";
    private static byte[] Hash(string value) => SHA256.HashData(Encoding.ASCII.GetBytes(value));

    internal async Task<KeyAccess?> Authenticate(string value, CancellationToken ct)
    {
        if (value.Length != Prefix.Length + 43 || !value.StartsWith(Prefix, StringComparison.Ordinal) ||
            !value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-')) return null;
        return await db.Database.SqlQuery<KeyAccess>($"""
            SELECT id AS "Id", actor_id AS "ActorId", revision AS "Revision", read_only AS "ReadOnly"
            FROM public.tracknet_integration_key
            WHERE key_hash = {Hash(value)} AND revoked_at IS NULL AND expires_at > now()
            """).SingleOrDefaultAsync(ct);
    }

    internal Task RecordUse(Guid id, CancellationToken ct) => db.Database.ExecuteSqlAsync($"""
        UPDATE public.tracknet_integration_key SET last_used_at = now()
        WHERE id = {id} AND (last_used_at IS NULL OR last_used_at < now() - interval '1 minute')
        """, ct);

    internal async Task<ApiKeyInfo[]> List(CancellationToken ct)
    {
        var rows = await db.Database.SqlQueryRaw<KeyRow>("""
            SELECT id AS "Id", name AS "Name", read_only AS "ReadOnly", created_at AS "CreatedAt",
                   expires_at AS "ExpiresAt", last_used_at AS "LastUsedAt", revoked_at AS "RevokedAt",
                   rights AS "Rights", vehicle_group_ids AS "VehicleGroupIds"
            FROM public.tracknet_integration_key ORDER BY created_at DESC
            """).ToArrayAsync(ct);
        return rows.Select(r => new ApiKeyInfo(r.Id, r.Name, r.ReadOnly, r.CreatedAt, r.ExpiresAt,
            r.LastUsedAt, r.RevokedAt, UserRights.Parse(r.Rights), r.VehicleGroupIds)).ToArray();
    }

    private async Task<string> Validate(EditApiKey input, CurrentUser actor, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > 100 || input.Name.Any(char.IsControl)
            || input.Rights?.Valid() != true || input.VehicleGroupIds == null)
            throw new ManagementException(400, "Перевірте назву, права та групи ТС.");
        if (input.Rights.Users != new ModuleRights() || !UserRights.Parse(actor.Rights.GetRawText()).Contains(input.Rights))
            throw new ManagementException(403, "Неможливо надати ці права.");
        var groups = input.VehicleGroupIds;
        if (groups.Length > 0 && await db.VehicleGroups.CountAsync(g => groups.Contains(g.Id), ct) != groups.Length)
            throw new ManagementException(400, "Перевірте групи ТС.");
        return System.Text.Json.JsonSerializer.Serialize(input.Rights, UserRights.JsonOptions);
    }

    internal async Task<IssuedApiKey> Create(CreateApiKey input, CurrentUser actor, CancellationToken ct)
    {
        if (input.ValidDays is < 1 or > 365) throw new ManagementException(400, "Термін від 1 до 365 днів.");
        var rights = await Validate(new(input.Name, input.Rights, input.VehicleGroupIds, input.ReadOnly), actor, ct);
        var secret = Prefix + WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO public.tracknet_integration_key (id, name, key_hash, read_only, expires_at, rights, vehicle_group_ids)
            VALUES ({id}, {input.Name.Trim()}, {Hash(secret)}, {input.ReadOnly}, now() + {input.ValidDays} * interval '24 hours',
                    {rights}, {input.VehicleGroupIds})
            """, ct);
        return new((await List(ct)).Single(k => k.Id == id), secret);
    }

    internal async Task Update(Guid key, EditApiKey input, CurrentUser actor, CancellationToken ct)
    {
        var rights = await Validate(input, actor, ct);
        var changed = await db.Database.ExecuteSqlAsync($"""
            UPDATE public.tracknet_integration_key SET name = {input.Name.Trim()}, read_only = {input.ReadOnly},
                rights = {rights}, vehicle_group_ids = {input.VehicleGroupIds}, revision = revision + 1
            WHERE id = {key} AND revoked_at IS NULL AND expires_at > now()
            """, ct);
        if (changed == 0) throw new ManagementException(404, "Активний ключ не знайдено.");
    }

    internal async Task Revoke(Guid key, CancellationToken ct)
    {
        var changed = await db.Database.ExecuteSqlAsync($"""
            UPDATE public.tracknet_integration_key SET revoked_at = COALESCE(revoked_at, now()) WHERE id = {key}
            """, ct);
        if (changed == 0) throw new ManagementException(404, "Ключ не знайдено.");
    }
}

internal sealed class ApiKeyHandler(IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger, UrlEncoder encoder, ApiKeys keys, IUserDirectory users)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "TrackNetApiKey";
    public const string Header = "X-API-Key";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var values = Request.Headers[Header];
        var ct = Context.RequestAborted;
        var key = values.Count == 1 ? await keys.Authenticate(values[0] ?? "", ct) : null;
        if (key is null || await users.FindEnabledAsync(key.ActorId, ct) is not { } user ||
            user.SessionVersion != key.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture))
            return AuthenticateResult.Fail("Invalid API key.");
        var identity = new ClaimsIdentity([
            new Claim(AuthenticationExtensions.UserIdClaim, user.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new Claim(AuthenticationExtensions.SessionVersionClaim, user.SessionVersion),
            new Claim(ClaimTypes.Name, user.Username),
            new Claim(ClaimTypes.Role, user.Role)
        ], SchemeName);
        Context.Items[typeof(CurrentUser)] = user;
        Context.Items[typeof(KeyAccess)] = key;
        await keys.RecordUse(key.Id, ct);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }
}

internal sealed class ApiKeyAllowed;

internal static class ApiKeyAuthorization
{
    internal static RouteHandlerBuilder AllowApiKeys(this RouteHandlerBuilder route) =>
        route.WithMetadata(new ApiKeyAllowed());

    internal static Task ValidateBrowserRequestAsync(this IAntiforgery antiforgery, HttpContext http) =>
        http.Items[typeof(KeyAccess)] is KeyAccess ? Task.CompletedTask : antiforgery.ValidateRequestAsync(http);

    internal static async Task EnforceApiKeyAccess(HttpContext http, RequestDelegate next)
    {
        if (http.Request.Headers.ContainsKey(ApiKeyHandler.Header))
        {
            if (http.Items[typeof(KeyAccess)] is not KeyAccess key)
            {
                http.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }
            if (http.GetEndpoint()?.Metadata.GetMetadata<ApiKeyAllowed>() is null ||
                (key.ReadOnly && !HttpMethods.IsGet(http.Request.Method)))
            {
                http.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
        }
        await next(http);
    }
}
