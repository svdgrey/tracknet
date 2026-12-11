using Microsoft.AspNetCore.Identity;
using TrackNet.Api.Authentication;

namespace TrackNet.Api.Users;

public interface IIdentityUsers
{
    Task SaveAsync(int id, UserEdit user, CancellationToken ct);
    Task DeleteAsync(int id, CancellationToken ct);
}

public sealed class LocalIdentityUsers(UserManager<LocalAccount> users) : IIdentityUsers
{
    public async Task SaveAsync(int id, UserEdit input, CancellationToken ct)
    {
        var account = await users.FindByIdAsync(id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (account is null)
        {
            if (string.IsNullOrEmpty(input.Password))
                throw new ManagementException(400, "Спочатку перенесіть обліковий запис або задайте новий пароль.");
            Check(await users.CreateAsync(new LocalAccount { Id = id, Username = input.Username }, input.Password));
            return;
        }
        account.Username = input.Username;
        if (!string.IsNullOrEmpty(input.Password))
        {
            // Validate before replacing the hash. No provider, reset token or password crosses the browser.
            foreach (var validator in users.PasswordValidators)
                Check(await validator.ValidateAsync(users, account, input.Password));
            account.PasswordHash = users.PasswordHasher.HashPassword(account, input.Password);
            account.SecurityStamp = Guid.NewGuid().ToString();
            account.AccessFailedCount = 0;
            account.LockoutEnd = null;
        }
        Check(await users.UpdateAsync(account));
    }

    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        var account = await users.FindByIdAsync(id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (account is not null) Check(await users.DeleteAsync(account));
    }

    private static void Check(IdentityResult result)
    {
        if (!result.Succeeded) throw new ManagementException(409, "Не вдалося зберегти обліковий запис. Перевірте логін і пароль та повторіть спробу.");
    }
}
