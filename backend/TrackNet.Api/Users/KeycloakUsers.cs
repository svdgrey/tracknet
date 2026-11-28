using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace TrackNet.Api.Users;

public interface IIdentityUsers
{
    Task SaveAsync(int id, UserEdit user, CancellationToken ct);
    Task DeleteAsync(int id, CancellationToken ct);
}

// The web login client has no administrative roles. This client uses a separate service account.
public sealed class KeycloakUsers(HttpClient http, IConfiguration configuration, IHostEnvironment environment) : IIdentityUsers
{
    private async Task<string> Authenticate(CancellationToken ct)
    {
        var authority = configuration["Authentication:Authority"]?.TrimEnd('/');
        var secret = configuration["IdentityManagement:ClientSecret"];
        if (!Uri.TryCreate(authority, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(secret) ||
            (uri.Scheme != "https" && !environment.IsDevelopment()))
            throw new ManagementException(503, "Службу облікових записів не налаштовано.");
        var realmStart = authority!.LastIndexOf("/realms/", StringComparison.Ordinal);
        if (realmStart < 0) throw new ManagementException(503, "Некоректна адреса служби облікових записів.");
        using var response = await http.PostAsync(authority + "/protocol/openid-connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials", ["client_id"] = configuration["IdentityManagement:ClientId"] ?? "tracknet-management", ["client_secret"] = secret
        }), ct);
        await Check(response);
        var token = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.GetProperty("access_token").GetString());
        return authority[..realmStart] + "/admin" + authority[realmStart..] + "/users";
    }

    private async Task<string?> Find(string url, int id, CancellationToken ct)
    {
        using var response = await http.GetAsync(url + "?q=" + Uri.EscapeDataString($"tracknet_user_id:{id}") + "&max=2", ct);
        await Check(response);
        var users = await response.Content.ReadFromJsonAsync<JsonElement[]>(ct) ?? [];
        if (users.Length > 1) throw new ManagementException(409, "Знайдено кілька облікових записів з однаковим зв'язком.");
        if (users.Length == 0) return null;
        var user = users[0];
        if (user.GetProperty("attributes").GetProperty("tracknet_user_id")[0].GetString() != id.ToString(System.Globalization.CultureInfo.InvariantCulture))
            throw new ManagementException(409, "Некоректний зв'язок облікового запису.");
        return user.GetProperty("id").GetString();
    }

    public async Task SaveAsync(int id, UserEdit user, CancellationToken ct)
    {
        var url = await Authenticate(ct);
        var key = await Find(url, id, ct);
        var body = new { username = user.Username, firstName = user.Firstname, lastName = user.Lastname,
            email = string.IsNullOrEmpty(user.Email) ? null : user.Email, enabled = false,
            attributes = new Dictionary<string, string[]> { ["tracknet_user_id"] = [id.ToString(System.Globalization.CultureInfo.InvariantCulture)] } };
        if (key is null)
        {
            if (string.IsNullOrEmpty(user.Password)) throw new ManagementException(400, "Для нового облікового запису потрібен пароль.");
            using var created = await http.PostAsJsonAsync(url, body, ct);
            await Check(created);
            key = await Find(url, id, ct) ?? throw new ManagementException(503, "Не вдалося знайти створений обліковий запис.");
        }
        else
        {
            using var updated = await http.PutAsJsonAsync(url + "/" + Uri.EscapeDataString(key), body, ct);
            await Check(updated);
        }
        var endpoint = url + "/" + Uri.EscapeDataString(key);
        // Revoke provider sessions as well as the application's local session version.
        using var logout = await http.PostAsync(endpoint + "/logout", null, ct);
        await Check(logout);
        if (!string.IsNullOrEmpty(user.Password))
        {
            using var reset = await http.PutAsJsonAsync(endpoint + "/reset-password", new { type = "password", value = user.Password, temporary = false }, ct);
            await Check(reset);
        }
        using var enabled = await http.PutAsJsonAsync(endpoint, new { enabled = user.Enabled }, ct);
        await Check(enabled);
    }

    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        var url = await Authenticate(ct);
        var key = await Find(url, id, ct);
        if (key is null) return;
        using var response = await http.DeleteAsync(url + "/" + Uri.EscapeDataString(key), ct);
        if (response.StatusCode != HttpStatusCode.NotFound) await Check(response);
    }

    private static Task Check(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
            throw new ManagementException(response.StatusCode == HttpStatusCode.Conflict ? 409 : 503,
                response.StatusCode == HttpStatusCode.Conflict ? "Ім'я користувача вже зайняте." : "Служба облікових записів відхилила зміну. Перевірте налаштування та повторіть збереження.");
        return Task.CompletedTask;
    }
}
