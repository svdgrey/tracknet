using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TrackNet.Api.Authentication;
using TrackNet.Api.Modules;
using TrackNet.Api.Users;
using TrackNet.Data;
using Xunit;

namespace TrackNet.Api.Tests;

[Collection("Database")]
public sealed class ModuleTraceDatabaseTests
{
    private sealed class Directory : IUserDirectory
    {
        public CurrentUser User = new(42, "admin", "", "", "ROLE_USER", 1,
            JsonSerializer.SerializeToElement(new UserRights(new(), new(true, true), new()) { Modules = new(true, true) }, UserRights.JsonOptions));
        public Task<CurrentUser?> FindEnabledAsync(int id, CancellationToken ct) => Task.FromResult<CurrentUser?>(User);
    }
    [ManagementDatabaseFact]
    public Task MetadataWorksOnOldSchemaAndRechecksPermissions() => OtherCollectorRegistrationTests.Database(async source =>
    {
        await using (var setup = source.CreateCommand("""
            ALTER TABLE module DROP COLUMN device_name;
            CREATE TABLE user_group(id int primary key,system bool);
            CREATE TABLE principal(id int primary key,enabled bool,group_id int);
            INSERT INTO user_group VALUES(1,true);
            INSERT INTO principal VALUES(42,true,1);
            INSERT INTO module(id,serial_no,state) VALUES(5,'404426333',false);
            """)) await setup.ExecuteNonQueryAsync();
        await using var db = new TrackNetDbContext(new DbContextOptionsBuilder<TrackNetDbContext>().UseNpgsql(source).Options);
        var directory = new Directory(); var access = new ModuleTraceAccess(directory, db); var actor = directory.User;
        var info = await access.Check(actor, 5, default);
        Assert.Equal("404426333", info.SerialNo); Assert.Null(info.DeviceName);
        Assert.Equal(404, (await Assert.ThrowsAsync<ManagementException>(() => access.Check(actor, 7, default))).Status);
        await using (var demote = source.CreateCommand("UPDATE user_group SET system=false")) await demote.ExecuteNonQueryAsync();
        Assert.Equal(403, (await Assert.ThrowsAsync<ManagementException>(() => access.Check(actor, 5, default))).Status);
        directory.User = directory.User with { SessionVersion = "changed" };
        Assert.Equal(401, (await Assert.ThrowsAsync<ManagementException>(() => access.Check(actor, 5, default))).Status);
    });
}
