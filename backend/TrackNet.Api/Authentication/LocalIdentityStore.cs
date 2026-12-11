using System.Globalization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace TrackNet.Api.Authentication;

// ID is the existing principal.id. Profiles, groups and rights remain in their legacy tables.
public sealed class LocalAccount
{
    public int Id { get; set; }
    public string Username { get; set; } = "";
    public string NormalizedUsername { get; set; } = "";
    public string? PasswordHash { get; set; }
    public string SecurityStamp { get; set; } = Guid.NewGuid().ToString();
    public string ConcurrencyStamp { get; set; } = Guid.NewGuid().ToString();
    public int AccessFailedCount { get; set; }
    public DateTimeOffset? LockoutEnd { get; set; }
    public string? KeycloakId { get; set; }
}

public sealed class IdentityDatabase(DbContextOptions<IdentityDatabase> options) : DbContext(options)
{
    public DbSet<LocalAccount> Accounts => Set<LocalAccount>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        var account = model.Entity<LocalAccount>();
        account.ToTable("tracknet_identity_user", "public");
        account.HasKey(a => a.Id);
        account.Property(a => a.Id).HasColumnName("id").ValueGeneratedNever();
        account.Property(a => a.Username).HasColumnName("username").HasMaxLength(256);
        account.Property(a => a.NormalizedUsername).HasColumnName("normalized_username").HasMaxLength(256);
        account.HasIndex(a => a.NormalizedUsername).IsUnique();
        account.Property(a => a.PasswordHash).HasColumnName("password_hash");
        account.Property(a => a.SecurityStamp).HasColumnName("security_stamp");
        account.Property(a => a.ConcurrencyStamp).HasColumnName("concurrency_stamp").IsConcurrencyToken();
        account.Property(a => a.AccessFailedCount).HasColumnName("access_failed_count");
        account.Property(a => a.LockoutEnd).HasColumnName("lockout_end");
        account.Property(a => a.KeycloakId).HasColumnName("keycloak_id");
    }
}

/// <summary>ASP.NET Core Identity storage adapter for the existing integer user IDs.</summary>
public sealed class LocalIdentityStore(IdentityDatabase db) : IUserPasswordStore<LocalAccount>,
    IUserSecurityStampStore<LocalAccount>, IUserLockoutStore<LocalAccount>
{
    public void Dispose() { } // The scoped DbContext is disposed by DI.
    public Task<string> GetUserIdAsync(LocalAccount user, CancellationToken ct) => Task.FromResult(user.Id.ToString(CultureInfo.InvariantCulture));
    public Task<string?> GetUserNameAsync(LocalAccount user, CancellationToken ct) => Task.FromResult<string?>(user.Username);
    public Task SetUserNameAsync(LocalAccount user, string? name, CancellationToken ct) { user.Username = name ?? ""; return Task.CompletedTask; }
    public Task<string?> GetNormalizedUserNameAsync(LocalAccount user, CancellationToken ct) => Task.FromResult<string?>(user.NormalizedUsername);
    public Task SetNormalizedUserNameAsync(LocalAccount user, string? name, CancellationToken ct) { user.NormalizedUsername = name ?? ""; return Task.CompletedTask; }
    public Task<LocalAccount?> FindByIdAsync(string id, CancellationToken ct) => int.TryParse(id, out var key)
        ? db.Accounts.SingleOrDefaultAsync(a => a.Id == key, ct) : Task.FromResult<LocalAccount?>(null);
    public Task<LocalAccount?> FindByNameAsync(string name, CancellationToken ct) => db.Accounts.SingleOrDefaultAsync(a => a.NormalizedUsername == name, ct);
    public Task SetPasswordHashAsync(LocalAccount user, string? hash, CancellationToken ct) { user.PasswordHash = hash; return Task.CompletedTask; }
    public Task<string?> GetPasswordHashAsync(LocalAccount user, CancellationToken ct) => Task.FromResult(user.PasswordHash);
    public Task<bool> HasPasswordAsync(LocalAccount user, CancellationToken ct) => Task.FromResult(user.PasswordHash != null);
    public Task SetSecurityStampAsync(LocalAccount user, string stamp, CancellationToken ct) { user.SecurityStamp = stamp; return Task.CompletedTask; }
    public Task<string?> GetSecurityStampAsync(LocalAccount user, CancellationToken ct) => Task.FromResult<string?>(user.SecurityStamp);
    public Task<DateTimeOffset?> GetLockoutEndDateAsync(LocalAccount user, CancellationToken ct) => Task.FromResult(user.LockoutEnd);
    public Task SetLockoutEndDateAsync(LocalAccount user, DateTimeOffset? end, CancellationToken ct) { user.LockoutEnd = end; return Task.CompletedTask; }
    public Task<int> IncrementAccessFailedCountAsync(LocalAccount user, CancellationToken ct) => Task.FromResult(++user.AccessFailedCount);
    public Task ResetAccessFailedCountAsync(LocalAccount user, CancellationToken ct) { user.AccessFailedCount = 0; return Task.CompletedTask; }
    public Task<int> GetAccessFailedCountAsync(LocalAccount user, CancellationToken ct) => Task.FromResult(user.AccessFailedCount);
    public Task<bool> GetLockoutEnabledAsync(LocalAccount user, CancellationToken ct) => Task.FromResult(true);
    public Task SetLockoutEnabledAsync(LocalAccount user, bool enabled, CancellationToken ct) => Task.CompletedTask;

    public Task<IdentityResult> CreateAsync(LocalAccount user, CancellationToken ct) { db.Accounts.Add(user); return Save(ct); }
    public Task<IdentityResult> DeleteAsync(LocalAccount user, CancellationToken ct) { db.Accounts.Remove(user); return Save(ct); }
    public Task<IdentityResult> UpdateAsync(LocalAccount user, CancellationToken ct)
    {
        user.ConcurrencyStamp = Guid.NewGuid().ToString();
        return Save(ct);
    }
    private async Task<IdentityResult> Save(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); return IdentityResult.Success; }
        catch (DbUpdateConcurrencyException) { return IdentityResult.Failed(new IdentityErrorDescriber().ConcurrencyFailure()); }
        catch (DbUpdateException e) when (e.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        { return IdentityResult.Failed(new IdentityError { Code = "DuplicateAccount", Description = "Account already exists." }); }
    }
}
