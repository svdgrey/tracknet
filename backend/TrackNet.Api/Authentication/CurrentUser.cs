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
        if (id < 0) return await ApiKeys.Resolve(db, id, cancellationToken);
        // The legacy column becomes a random revocation marker when managed here. It is never
        // used to authenticate or returned to clients; only its digest enters the encrypted ticket.
        var user = await db.Principals.AsNoTracking().Where(p => p.Id == id && p.Enabled)
            .Select(p => new { p.Id, p.Username, p.Firstname, p.Lastname, Role = p.Authority.Name,
                p.GroupId, p.Password, System = p.Group != null && p.Group.System, Rights = p.Group == null ? null : p.Group.Rights })
            .SingleOrDefaultAsync(cancellationToken);
        if (user is null) return null;
        var rights = JsonSerializer.SerializeToElement(Users.UserRights.Parse(user.Rights, user.System), Users.UserRights.JsonOptions);
        return new(user.Id, user.Username, user.Firstname, user.Lastname, user.Role, user.GroupId, rights)
        { SessionVersion = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(user.Password))) };
    }
}
