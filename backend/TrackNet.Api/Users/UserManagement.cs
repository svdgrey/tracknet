using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TrackNet.Api.Authentication;
using TrackNet.Data;
using TrackNet.Data.Entities;

namespace TrackNet.Api.Users;

public sealed class UserManagement(TrackNetDbContext db, IIdentityUsers identity)
{
    public IQueryable<UserView> Users => db.Principals.AsNoTracking().OrderBy(p => p.Username)
        .Select(p => new UserView(p.Id, p.Username, p.Firstname, p.Lastname, p.Email, p.Enabled, p.GroupId));
    private Task<UserView?> FindUser(int id, CancellationToken ct) => db.Principals.AsNoTracking().Where(p => p.Id == id)
        .Select(p => new UserView(p.Id, p.Username, p.Firstname, p.Lastname, p.Email, p.Enabled, p.GroupId)).SingleOrDefaultAsync(ct);

    // Session-scoped database lock spans the durable disabled state and the credential operation.
    // Unlike an in-process mutex it also protects multiple API instances. No schema additions.
    public async Task<T> Locked<T>(Func<Task<T>> action, CancellationToken ct)
    {
        await db.Database.OpenConnectionAsync(ct);
        var locked = false;
        try
        {
            locked = await db.Database.SqlQueryRaw<bool>("SELECT pg_try_advisory_lock(741096251) AS \"Value\"").SingleAsync(ct);
            if (!locked) throw new ManagementException(409, "Інша зміна ще виконується. Повторіть спробу.");
            return await action();
        }
        finally
        {
            try { if (locked) await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_unlock(741096251)", CancellationToken.None); }
            finally { await db.Database.CloseConnectionAsync(); }
        }
    }

    private static UserRights Rights(CurrentUser actor) => UserRights.Parse(actor.Rights.GetRawText());
    private static void Demand(bool allowed) { if (!allowed) throw new ManagementException(403, "Недостатньо прав для цієї зміни."); }
    private async Task CheckGroup(int? id, CurrentUser actor, CancellationToken ct)
    {
        if (id is null) return;
        var group = await db.UserGroups.AsNoTracking().SingleOrDefaultAsync(g => g.Id == id, ct)
            ?? throw new ManagementException(400, "Групу не знайдено.");
        Demand(Rights(actor).Contains(UserRights.Parse(group.Rights, group.System)));
    }

    public async Task<int> SaveUser(int id, UserEdit input, CurrentUser actor, CancellationToken ct)
    {
        if (id == actor.Id) throw new ManagementException(409, "Змінити власний обліковий запис має інший адміністратор.");
        if (input.Username is null || !System.Text.RegularExpressions.Regex.IsMatch(input.Username, "^[a-zA-Z0-9_.@-]{1,100}$") ||
            input.Firstname is null || input.Lastname is null || input.Email is null || input.Firstname.Length > 100 || input.Lastname.Length > 100 || input.Email.Length > 254 ||
            (input.Email.Length > 0 && !System.Net.Mail.MailAddress.TryCreate(input.Email, out _)) || input.VehicleGroupIds is null || input.VehicleGroupIds.Length > 1000 ||
            (!string.IsNullOrEmpty(input.Password) && (input.Password.Length < 12 || input.Password.Length > 128)) || (id == 0 && string.IsNullOrEmpty(input.Password)))
            throw new ManagementException(400, "Перевірте поля. Логін: латиниця, цифри, . _ @ -. Новий пароль: від 12 до 128 символів.");
        var username = input.Username.ToLowerInvariant();
        input = input with { Username = username };
        if (await db.Principals.AnyAsync(p => p.Id != id && p.Username.ToLower() == username, ct))
            throw new ManagementException(409, "Ім'я користувача вже зайняте.");
        await CheckGroup(input.GroupId, actor, ct);
        var vehicleIds = input.VehicleGroupIds.Distinct().ToArray();
        if (await db.VehicleGroups.CountAsync(g => vehicleIds.Contains(g.Id), ct) != vehicleIds.Length)
            throw new ManagementException(400, "Групу транспорту не знайдено.");
        // Only the system administrator group may delegate arbitrary vehicle visibility.
        var system = await db.UserGroups.AnyAsync(g => g.Id == actor.GroupId && g.System, ct);
        if (!system)
        {
            var visible = await db.VehicleGroupVisibilities.Where(v => v.UserId == actor.Id).Select(v => v.VehicleGroupId).ToArrayAsync(ct);
            Demand(vehicleIds.All(v => visible.Contains(v)));
        }
        UserView? previous = id == 0 ? null : await FindUser(id, ct);
        if (id != 0 && previous is null) throw new ManagementException(404, "Користувача не знайдено.");
        if (previous is not null) await CheckGroup(previous.GroupId, actor, ct);

        // Persist an inaccessible account BEFORE changing credentials. A crash cannot leave an
        // active half-updated account. Retry uses the returned DB id and immutable user ID.
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            if (id == 0)
            {
                var authority = await db.UserAuthorities.Where(a => a.Name == "ROLE_USER").Select(a => a.Id).FirstAsync(ct);
                var row = new Principal { Username = username, Firstname = input.Firstname, Lastname = input.Lastname, Email = input.Email,
                    Enabled = false, GroupId = input.GroupId, AuthorityId = authority, Password = "!identity:" + Convert.ToHexString(RandomNumberGenerator.GetBytes(32)) };
                db.Principals.Add(row);
                await db.SaveChangesAsync(ct);
                id = row.Id;
            }
            else
            {
                var stamp = "!identity:" + Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                await db.Principals.Where(p => p.Id == id).ExecuteUpdateAsync(set => set.SetProperty(p => p.Username, username)
                    .SetProperty(p => p.Firstname, input.Firstname).SetProperty(p => p.Lastname, input.Lastname).SetProperty(p => p.Email, input.Email)
                    .SetProperty(p => p.GroupId, input.GroupId).SetProperty(p => p.Enabled, false).SetProperty(p => p.Password, stamp), ct);
            }
            await db.Database.ExecuteSqlAsync($"DELETE FROM public.vehicle_group_visibility WHERE user_id = {id}", ct);
            foreach (var group in vehicleIds)
                await db.Database.ExecuteSqlAsync($"INSERT INTO public.vehicle_group_visibility (user_id,vehicle_group_id) VALUES ({id},{group})", ct);
            await transaction.CommitAsync(ct);
        }
        try
        {
            await identity.SaveAsync(id, input, ct);
            await db.Principals.Where(p => p.Id == id).ExecuteUpdateAsync(set => set.SetProperty(p => p.Enabled, input.Enabled), ct);
        }
        catch (Exception ex) when (ex is ManagementException or HttpRequestException or OperationCanceledException)
        {
            throw new ManagementException(503, "Зміни збережено, але обліковий запис вимкнено: синхронізацію не завершено. Повторіть збереження цієї картки." +
                (ex is ManagementException managed ? " " + managed.Message : ""), id);
        }
        return id;
    }

    public async Task DeleteUser(int id, CurrentUser actor, CancellationToken ct)
    {
        if (id == actor.Id) throw new ManagementException(409, "Неможливо видалити власний обліковий запис.");
        var user = await FindUser(id, ct) ?? throw new ManagementException(404, "Користувача не знайдено.");
        await CheckGroup(user.GroupId, actor, ct);
        var stamp = "!identity:" + Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        await db.Principals.Where(p => p.Id == id).ExecuteUpdateAsync(set => set.SetProperty(p => p.Enabled, false).SetProperty(p => p.Password, stamp), ct);
        try { await identity.DeleteAsync(id, ct); }
        catch (Exception ex) when (ex is ManagementException or HttpRequestException or OperationCanceledException)
        { throw new ManagementException(503, "Користувача вимкнено. Видалення не завершено; повторіть видалення.", id); }
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"DELETE FROM public.vehicle_group_visibility WHERE user_id = {id}", ct);
        await db.Database.ExecuteSqlAsync($"DELETE FROM public.vehicle_visibility WHERE user_id = {id}", ct);
        await db.Principals.Where(p => p.Id == id).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public async Task<int> SaveGroup(int id, GroupEdit input, CurrentUser actor, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Length > 100 || input.VehiclePattern?.Length > 200 ||
            input.Rights is not { Map: not null, Vehicles: not null, Users: not null })
            throw new ManagementException(400, "Перевірте назву та права групи.");
        Demand(Rights(actor).Contains(input.Rights));
        UserGroup group;
        if (id == 0) { group = new UserGroup(); db.UserGroups.Add(group); }
        else
        {
            group = await db.UserGroups.SingleOrDefaultAsync(g => g.Id == id, ct) ?? throw new ManagementException(404, "Групу не знайдено.");
            Demand(!group.System && group.Id != actor.GroupId && Rights(actor).Contains(UserRights.Parse(group.Rights, group.System)));
        }
        group.Name = input.Name.Trim(); group.VehiclePattern = input.VehiclePattern;
        group.Rights = JsonSerializer.Serialize(input.Rights, UserRights.JsonOptions);
        await db.SaveChangesAsync(ct);
        return group.Id;
    }

    public async Task DeleteGroup(int id, CurrentUser actor, CancellationToken ct)
    {
        var group = await db.UserGroups.AsNoTracking().SingleOrDefaultAsync(g => g.Id == id, ct) ?? throw new ManagementException(404, "Групу не знайдено.");
        Demand(!group.System && group.Id != actor.GroupId && Rights(actor).Contains(UserRights.Parse(group.Rights, group.System)));
        if (await db.Principals.AnyAsync(p => p.GroupId == id, ct)) throw new ManagementException(409, "Спочатку перенесіть користувачів до іншої групи.");
        await db.UserGroups.Where(g => g.Id == id).ExecuteDeleteAsync(ct);
    }
}

