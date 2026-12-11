using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using TrackNet.Data;
using TrackNet.Data.Migrations;

namespace TrackNet.Api.Authentication;

public sealed record ImportSummary(int Created, int AlreadyImported, int Disabled, bool Applied);

/// <summary>Explicit, atomic import. Neither startup nor login falls back to legacy plaintext passwords.</summary>
public sealed class UserImport(IdentityDatabase database, TrackNetDbContext profiles, IPasswordHasher<LocalAccount> passwords)
{
    public async Task<ImportSummary> FromKeycloak(JsonElement realm, bool apply, CancellationToken ct)
    {
        if (realm.ValueKind == JsonValueKind.Array)
        {
            if (realm.GetArrayLength() != 1) throw new InvalidDataException("Export exactly one TrackNet realm.");
            realm = realm[0];
        }
        if (!realm.TryGetProperty("realm", out var name) || name.GetString() != "tracknet" || !realm.TryGetProperty("users", out var exported))
            throw new InvalidDataException("Expected a full tracknet realm export with users and credentials.");
        if (realm.TryGetProperty("enabled", out var realmEnabled) && !realmEnabled.GetBoolean())
            throw new InvalidDataException("The exported realm is disabled. Resolve its status before migration.");

        await using var transaction = await database.Database.BeginTransactionAsync(ct);
        await database.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(741096251)", ct);
        var existingProfiles = await profiles.Principals.AsNoTracking().ToDictionaryAsync(p => p.Id, ct);
        var existingAccounts = await database.Accounts.ToDictionaryAsync(a => a.Id, ct);
        var ids = new HashSet<int>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var subjects = new HashSet<string>(StringComparer.Ordinal);
        var created = 0; var skipped = 0; var disabled = 0;
        foreach (var entry in exported.EnumerateArray())
        {
            if (entry.TryGetProperty("serviceAccountClientId", out _)) continue;
            if (!entry.TryGetProperty("attributes", out var attributes) || !attributes.TryGetProperty("tracknet_user_id", out var link)
                || link.GetArrayLength() != 1 || !int.TryParse(link[0].GetString(), out var id) || !existingProfiles.TryGetValue(id, out var profile))
                throw new InvalidDataException("A Keycloak user has no unique existing tracknet_user_id. Resolve the mapping before import.");
            var username = entry.GetProperty("username").GetString()!;
            var subject = entry.GetProperty("id").GetString()!;
            if (string.IsNullOrWhiteSpace(subject) || !ids.Add(id) || !names.Add(username.ToUpperInvariant()) || !subjects.Add(subject)
                || !string.Equals(profile.Username, username, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"User {id}: duplicate or mismatched ID/username in export.");
            if (entry.TryGetProperty("federationLink", out var federation) && !string.IsNullOrEmpty(federation.GetString())
                || entry.TryGetProperty("federatedIdentities", out var federated) && federated.GetArrayLength() > 0
                || entry.TryGetProperty("requiredActions", out var actions) && actions.GetArrayLength() > 0)
                throw new InvalidDataException($"User {id}: external login or required actions need an explicit migration before import.");
            var credentials = entry.TryGetProperty("credentials", out var list) ? list.EnumerateArray().ToArray() : [];
            if (credentials.Any(c => c.GetProperty("type").GetString() != "password") || credentials.Length > 1)
                throw new InvalidDataException($"User {id}: unsupported credentials (for example OTP/WebAuthn). Import will not bypass them.");
            if (credentials.Any(c => c.TryGetProperty("temporary", out var temporary) && temporary.GetBoolean()))
                throw new InvalidDataException($"User {id}: change the temporary password in Keycloak before migration.");
            var enabled = entry.GetProperty("enabled").GetBoolean();
            if (credentials.Length == 0 && enabled)
                throw new InvalidDataException($"User {id}: no password hash. Use a full offline export, not Admin Console partial export.");
            var hash = credentials.Length == 0 ? null : MigratedPasswordHasher.Prefix + JsonSerializer.Serialize(ImportedPassword.FromKeycloak(credentials[0]));
            if (existingAccounts.TryGetValue(id, out var existing))
            {
                if (existing.KeycloakId != subject || existing.NormalizedUsername != username.ToUpperInvariant())
                    throw new InvalidDataException($"User {id}: existing local account conflicts with export.");
                skipped++; // Never restore an old password over one changed after migration.
                continue;
            }
            database.Accounts.Add(new LocalAccount { Id = id, Username = profile.Username, NormalizedUsername = profile.Username.ToUpperInvariant(),
                KeycloakId = subject, PasswordHash = hash });
            created++;
            if (apply) await database.Database.ExecuteSqlAsync(
                $"UPDATE public.principal SET password={"!identity:" + Guid.NewGuid().ToString("N")} WHERE id={id}", ct);
            if (!enabled && profile.Enabled)
            {
                disabled++;
                if (apply) await database.Database.ExecuteSqlAsync($"UPDATE public.principal SET enabled=false WHERE id={id}", ct);
            }
        }
        if (existingProfiles.Values.Any(p => p.Enabled && !ids.Contains(p.Id) && !existingAccounts.ContainsKey(p.Id)))
            throw new InvalidDataException("Some enabled TrackNet users are missing from the export. Import aborted; no users changed.");
        if (apply)
        {
            await database.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        return new(created, skipped, disabled, apply);
    }

    public async Task<ImportSummary> FromLegacy(bool apply, CancellationToken ct)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(ct);
        await database.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(741096251)", ct);
        var existing = await database.Accounts.Select(a => a.Id).ToArrayAsync(ct);
        var entries = await profiles.Principals.AsNoTracking().ToArrayAsync(ct);
        if (entries.Select(p => p.Username.ToUpperInvariant()).Distinct().Count() != entries.Length)
            throw new InvalidDataException("Legacy usernames are not unique ignoring case.");
        var created = 0;
        foreach (var entry in entries.Where(p => !existing.Contains(p.Id)))
        {
            if (string.IsNullOrEmpty(entry.Password) || entry.Password.StartsWith('!'))
                throw new InvalidDataException($"User {entry.Id}: legacy password unavailable. Import Keycloak export instead.");
            var account = new LocalAccount { Id = entry.Id, Username = entry.Username, NormalizedUsername = entry.Username.ToUpperInvariant() };
            account.PasswordHash = passwords.HashPassword(account, entry.Password);
            database.Accounts.Add(account);
            created++;
            // Remove plaintext only after a native hash was prepared in the same transaction.
            if (apply) await database.Database.ExecuteSqlAsync(
                $"UPDATE public.principal SET password={"!identity:" + Guid.NewGuid().ToString("N")} WHERE id={entry.Id}", ct);
        }
        if (apply) { await database.SaveChangesAsync(ct); await transaction.CommitAsync(ct); }
        return new(created, existing.Length, 0, apply);
    }
}

public static class UserImportCommand
{
    public static async Task<int> Run(IServiceProvider services, string[] args, CancellationToken ct = default)
    {
        try
        {
            var legacy = args.Contains("--import-legacy-users");
            var allowed = legacy ? new[] { "--import-legacy-users", "--apply" } : new[] { "--import-keycloak", "--apply" };
            var index = Array.IndexOf(args, "--import-keycloak");
            var path = index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
            if (legacy && index >= 0 || !legacy && (path is null || path.StartsWith("--", StringComparison.Ordinal))
                || args.Where((_, i) => legacy || i != index + 1).Any(a => !allowed.Contains(a)))
                throw new InvalidDataException("Usage: --import-keycloak <realm.json|-> [--apply] OR --import-legacy-users [--apply]. Without --apply: preview only.");
            await using var scope = services.CreateAsyncScope();
            var source = scope.ServiceProvider.GetRequiredService<LegacyDatabase>().Source
                ?? throw new InvalidDataException("ConnectionStrings:tracknet is required.");
            await new DatabaseMigrator(source).ApplyAsync(ct);
            var importer = scope.ServiceProvider.GetRequiredService<UserImport>();
            ImportSummary summary;
            if (legacy) summary = await importer.FromLegacy(args.Contains("--apply"), ct);
            else
            {
                using var stream = path == "-" ? Console.OpenStandardInput() : File.OpenRead(path!);
                using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
                summary = await importer.FromKeycloak(json.RootElement, args.Contains("--apply"), ct);
            }
            Console.WriteLine(JsonSerializer.Serialize(summary));
            return 0;
        }
        catch (InvalidDataException error) { Console.Error.WriteLine(error.Message); return 1; }
        catch (Exception error)
        {
            // Export contents, passwords, hashes and connection strings must never enter logs.
            Console.Error.WriteLine($"User import failed ({error.GetType().Name}). No import transaction was committed.");
            return 1;
        }
    }
}
