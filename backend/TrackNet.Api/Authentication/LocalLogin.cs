using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace TrackNet.Api.Authentication;

public sealed record LoginRequest(string Username, string Password);

public sealed class LocalLogin(UserManager<LocalAccount> users, IUserDirectory directory, IdentityDatabase database)
{
    public async Task<ClaimsPrincipal?> Authenticate(LoginRequest input, CancellationToken ct)
    {
        // Serialize attempts for this login across API instances. This prevents concurrent
        // password checks from bypassing the persisted lockout counter or resetting a password rehash.
        await using var transaction = await database.Database.BeginTransactionAsync(ct);
        var normalized = users.NormalizeName(input.Username);
        await database.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({normalized}, 741096252))", ct);
        var account = await users.FindByNameAsync(input.Username);
        if (account is null) return null;
        var profile = await directory.FindEnabledAsync(account.Id, ct);
        if (profile is null || await users.IsLockedOutAsync(account)) return null;
        if (!await users.CheckPasswordAsync(account, input.Password))
        {
            await users.AccessFailedAsync(account);
            await transaction.CommitAsync(ct);
            return null;
        }
        if (!(await users.ResetAccessFailedCountAsync(account)).Succeeded) return null;
        await transaction.CommitAsync(ct);
        var original = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(AuthenticationExtensions.UserIdClaim, account.Id.ToString(System.Globalization.CultureInfo.InvariantCulture))
        ], AuthenticationExtensions.CookieScheme));
        return AuthenticationExtensions.BuildPrincipal(original, profile);
    }
}
