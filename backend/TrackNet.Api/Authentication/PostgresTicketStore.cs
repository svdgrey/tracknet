using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;

namespace TrackNet.Api.Authentication;

public sealed class PostgresTicketStore(SessionDatabase database, IDataProtectionProvider protection) : ITicketStore
{
    private readonly IDataProtector protector = protection.CreateProtector("TrackNet.ServerSession.v1");

    public Task<string> StoreAsync(AuthenticationTicket ticket) => StoreAsync(ticket, CancellationToken.None);
    public Task RenewAsync(string key, AuthenticationTicket ticket) => RenewAsync(key, ticket, CancellationToken.None);
    public Task<AuthenticationTicket?> RetrieveAsync(string key) => RetrieveAsync(key, CancellationToken.None);
    public Task RemoveAsync(string key) => RemoveAsync(key, CancellationToken.None);

    public async Task<string> StoreAsync(AuthenticationTicket ticket, CancellationToken ct)
    {
        var expires = Expiration(ticket);
        await database.EnsureSchema(ct);
        var key = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var hash = KeyHash(key)!;
        var payload = protector.CreateProtector(hash).Protect(TicketSerializer.Default.Serialize(ticket));
        await using var command = database.Source.CreateCommand("""
            INSERT INTO public.tracknet_auth_session(key_hash, ticket, expires_at) VALUES ($1, $2, $3)
            """);
        command.Parameters.AddWithValue(hash);
        command.Parameters.AddWithValue(payload);
        command.Parameters.AddWithValue(expires);
        await command.ExecuteNonQueryAsync(ct);
        return key;
    }

    public async Task<AuthenticationTicket?> RetrieveAsync(string key, CancellationToken ct)
    {
        var hash = KeyHash(key);
        if (hash is null) return null;
        await database.EnsureSchema(ct);
        await using var command = database.Source.CreateCommand("""
            SELECT ticket FROM public.tracknet_auth_session
            WHERE key_hash=$1 AND expires_at > clock_timestamp()
            """);
        command.Parameters.AddWithValue(hash);
        if (await command.ExecuteScalarAsync(ct) is not byte[] payload) return null;
        try
        {
            var serialized = protector.CreateProtector(hash).Unprotect(payload);
            return TicketSerializer.Default.Deserialize(serialized);
        }
        catch (Exception error) when (error is CryptographicException or FormatException or IOException)
        {
            // An unreadable ticket never becomes an authenticated identity.
            return null;
        }
    }

    public async Task RenewAsync(string key, AuthenticationTicket ticket, CancellationToken ct)
    {
        var hash = KeyHash(key) ?? throw new InvalidOperationException("Invalid session key.");
        var expires = Expiration(ticket);
        await database.EnsureSchema(ct);
        var payload = protector.CreateProtector(hash).Protect(TicketSerializer.Default.Serialize(ticket));
        await using var command = database.Source.CreateCommand("""
            UPDATE public.tracknet_auth_session SET ticket=$2, expires_at=LEAST(expires_at,$3)
            WHERE key_hash=$1 AND expires_at > clock_timestamp()
            """);
        command.Parameters.AddWithValue(hash);
        command.Parameters.AddWithValue(payload);
        command.Parameters.AddWithValue(expires);
        // Update only: a racing renewal must never recreate a signed-out/expired session.
        if (await command.ExecuteNonQueryAsync(ct) != 1)
            throw new InvalidOperationException("Session has expired or was revoked. Sign in again.");
    }

    public async Task RemoveAsync(string key, CancellationToken ct)
    {
        var hash = KeyHash(key);
        if (hash is null) return;
        await database.EnsureSchema(ct);
        await using var command = database.Source.CreateCommand("DELETE FROM public.tracknet_auth_session WHERE key_hash=$1");
        command.Parameters.AddWithValue(hash);
        await command.ExecuteNonQueryAsync(ct);
    }

    public async Task<int> DeleteExpired(CancellationToken ct)
    {
        await database.EnsureSchema(ct);
        await using var command = database.Source.CreateCommand("""
            DELETE FROM public.tracknet_auth_session WHERE key_hash IN (
                SELECT key_hash FROM public.tracknet_auth_session
                WHERE expires_at <= clock_timestamp() ORDER BY expires_at LIMIT 1000
            )
            """);
        return await command.ExecuteNonQueryAsync(ct);
    }

    private static DateTimeOffset Expiration(AuthenticationTicket ticket) => ticket.Properties.ExpiresUtc
        ?? throw new InvalidOperationException("Server sessions require an explicit expiration.");

    private static string? KeyHash(string key) => key.Length == 43 && key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
        ? Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(key))) : null;
}
