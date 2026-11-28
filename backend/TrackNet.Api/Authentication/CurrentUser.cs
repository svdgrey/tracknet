using System.Text.Json;
using System.Text.Json.Serialization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using TrackNet.Data;

namespace TrackNet.Api.Authentication;

public sealed record CurrentUser(int Id, string Username, string Firstname, string Lastname,
    string Role, int? GroupId, JsonElement Rights)
{
    [JsonIgnore] public string SessionVersion { get; init; } = "";
}

public interface IUserDirectory
{
    Task<CurrentUser?> FindEnabledAsync(int id, CancellationToken cancellationToken);
}

public sealed class UserDirectory(TrackNetDbContext db) : IUserDirectory
{
    public async Task<CurrentUser?> FindEnabledAsync(int id, CancellationToken cancellationToken)
    {
        // The legacy column becomes a random revocation marker when managed here. It is never
        // used to authenticate or returned to clients; only its digest enters the encrypted ticket.
        var user = await db.Principals.AsNoTracking().Where(p => p.Id == id && p.Enabled)
            .Select(p => new { p.Id, p.Username, p.Firstname, p.Lastname, Role = p.Authority.Name,
                p.GroupId, p.Password, Rights = p.Group == null ? null : p.Group.Rights })
            .SingleOrDefaultAsync(cancellationToken);
        if (user is null) return null;
        JsonElement rights;
        try { rights = JsonSerializer.Deserialize<JsonElement>(user.Rights ?? "{}"); }
        catch (JsonException) { rights = JsonSerializer.Deserialize<JsonElement>("{}"); }
        if (rights.ValueKind != JsonValueKind.Object) rights = JsonSerializer.Deserialize<JsonElement>("{}");
        return new(user.Id, user.Username, user.Firstname, user.Lastname, user.Role, user.GroupId, rights)
        { SessionVersion = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(user.Password))) };
    }
}
