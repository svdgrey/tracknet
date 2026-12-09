using System.Collections.Concurrent;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace TrackNet.Api.Tests;

// Unit-test replacement only. Production always uses PostgreSQL.
internal sealed class TestTicketStore : ITicketStore
{
    private readonly ConcurrentDictionary<string, byte[]> tickets = new();
    public Task<string> StoreAsync(AuthenticationTicket ticket)
    {
        var key = Guid.NewGuid().ToString("N");
        tickets[key] = TicketSerializer.Default.Serialize(ticket);
        return Task.FromResult(key);
    }
    public Task RenewAsync(string key, AuthenticationTicket ticket)
    {
        tickets[key] = TicketSerializer.Default.Serialize(ticket);
        return Task.CompletedTask;
    }
    public Task<AuthenticationTicket?> RetrieveAsync(string key) => Task.FromResult(
        tickets.TryGetValue(key, out var bytes) ? TicketSerializer.Default.Deserialize(bytes) : null);
    public Task RemoveAsync(string key)
    {
        tickets.TryRemove(key, out _);
        return Task.CompletedTask;
    }
}
