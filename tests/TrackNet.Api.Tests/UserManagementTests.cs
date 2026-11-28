using Microsoft.EntityFrameworkCore;
using TrackNet.Api.Authentication;
using TrackNet.Api.Users;
using TrackNet.Data;
using Xunit;

namespace TrackNet.Api.Tests;

public sealed class ManagementDatabaseFactAttribute : FactAttribute
{
    public ManagementDatabaseFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("TRACKNET_TEST_WRITES") != "1" || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TRACKNET_TEST_CONNECTION")))
            Skip = "Run scripts/Test-Database.ps1 -ManagementWrites against the restored container.";
    }
}

[Collection("Database")]
public sealed class UserManagementTests
{
    private sealed class Identity : IIdentityUsers
    {
        public bool Fail { get; set; } = true;
        public Task SaveAsync(int id, UserEdit user, CancellationToken ct) => Fail ? throw new HttpRequestException("Simulated provider outage") : Task.CompletedTask;
        public Task DeleteAsync(int id, CancellationToken ct) => Fail ? throw new HttpRequestException("Simulated provider outage") : Task.CompletedTask;
    }

    [Fact]
    public void InvalidRightsFailClosedAndDelegationCannotIncreaseRights()
    {
        Assert.Equal(UserRights.Empty, UserRights.Parse("null"));
        Assert.Equal(UserRights.Empty, UserRights.Parse("invalid"));
        Assert.Equal(UserRights.Empty, UserRights.Parse("{\"users\":{\"edit\":true}}"));
        var view = new UserRights(new(true), new(), new());
        var edit = view with { Map = new(true, true) };
        Assert.False(view.Contains(edit));
        Assert.True(edit.Contains(view));
    }

    [ManagementDatabaseFact]
    public async Task ProviderFailurePersistsDisabledAccountAndRetryUsesSameId()
    {
        await using var db = new TrackNetDbContext(new DbContextOptionsBuilder<TrackNetDbContext>()
            .UseNpgsql(Environment.GetEnvironmentVariable("TRACKNET_TEST_CONNECTION")).Options);
        var actorId = await db.Principals.Where(p => p.Enabled && p.Group != null && p.Group.System).Select(p => p.Id).FirstAsync();
        var actor = (await new UserDirectory(db).FindEnabledAsync(actorId, default))!;
        var identity = new Identity();
        var service = new UserManagement(db, identity);
        var name = "integration-" + Guid.NewGuid().ToString("N");
        var input = new UserEdit(name, "Integration", "Test", "", true, null, [], "test-password-only-123");
        int? id = null;
        try
        {
            var failure = await Assert.ThrowsAsync<ManagementException>(() => service.Locked(() => service.SaveUser(0, input, actor, default), default));
            id = failure.UserId;
            Assert.NotNull(id);
            Assert.Equal(503, failure.Status);
            var row = await db.Principals.AsNoTracking().SingleAsync(p => p.Id == id);
            Assert.False(row.Enabled);
            Assert.StartsWith("!oidc:", row.Password);
            Assert.NotEqual(input.Password, row.Password);
            identity.Fail = false;
            Assert.Equal(id, await service.Locked(() => service.SaveUser(id!.Value, input, actor, default), default));
            Assert.Equal(1, await db.Principals.CountAsync(p => p.Username == name));
            var before = await new UserDirectory(db).FindEnabledAsync(id.Value, default);
            Assert.NotNull(before);
            identity.Fail = true;
            await Assert.ThrowsAsync<ManagementException>(() => service.Locked(async () => { await service.DeleteUser(id.Value, actor, default); return true; }, default));
            Assert.Null(await new UserDirectory(db).FindEnabledAsync(id.Value, default));
            identity.Fail = false;
            await service.Locked(() => service.SaveUser(id.Value, input, actor, default), default);
            var after = await new UserDirectory(db).FindEnabledAsync(id.Value, default);
            Assert.NotEqual(before.SessionVersion, after!.SessionVersion);
            await service.Locked(async () => { await service.DeleteUser(id.Value, actor, default); return true; }, default);
            Assert.False(await db.Principals.AnyAsync(p => p.Id == id));
        }
        finally
        {
            // The fake provider never creates identities; remove only this test's uniquely named row.
            await db.Principals.Where(p => p.Username == name).ExecuteDeleteAsync();
        }
    }
}
