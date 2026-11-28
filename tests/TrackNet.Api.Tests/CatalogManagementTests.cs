using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using TrackNet.Api.Catalogs;
using TrackNet.Api.Users;
using TrackNet.Data;
using TrackNet.Data.Entities;
using Xunit;

namespace TrackNet.Api.Tests;

[Collection("Database")]
public sealed class CatalogManagementTests
{
    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("   ")] [InlineData("a\nb")]
    public void EmptyAndControlValuesAreRejected(string? value) => Assert.Equal(400, Assert.Throws<ManagementException>(() => CatalogManagement.Validate(value)).Status);
    [ManagementDatabaseFact]
    public async Task CatalogsEnforceConflictsDuplicatesReferencesAndSystemAccess()
    {
        await using var db = new TrackNetDbContext(new DbContextOptionsBuilder<TrackNetDbContext>().UseNpgsql(Environment.GetEnvironmentVariable("TRACKNET_TEST_CONNECTION")).Options);
        var name = "catalog-test-" + Guid.NewGuid().ToString("N");
        var catalog = new CatalogName { Id = -Random.Shared.Next(1, int.MaxValue), Name = name, Locale = "uk", LocalizedName = name };
        db.Add(catalog); await db.SaveChangesAsync();
        var service = new CatalogManagement(db, new EphemeralDataProtectionProvider());
        var admin = await db.Principals.Where(p => p.Enabled && p.Group != null && p.Group.System).Select(p => p.Id).FirstAsync();
        var vehicle = new Vehicle { Name = name, ImageId = 1 };
        try
        {
            Assert.Empty(await service.List(admin, catalog.Id, default));
            Assert.Equal(403, (await Assert.ThrowsAsync<ManagementException>(() => service.Save(int.MaxValue, catalog.Id, 0, new(name, null), default))).Status);
            var item = await service.Save(admin, catalog.Id, 0, new("  " + name + "  ", null), default); Assert.Equal(name, item.Value);
            Assert.Equal(409, (await Assert.ThrowsAsync<ManagementException>(() => service.Save(admin, catalog.Id, 0, new(name.ToUpperInvariant(), null), default))).Status);
            var updated = await service.Save(admin, catalog.Id, item.Id, new(name + "-renamed", item.Version), default);
            Assert.Equal(409, (await Assert.ThrowsAsync<ManagementException>(() => service.Save(admin, catalog.Id, item.Id, new(name, item.Version), default))).Status);
            Assert.Equal(409, (await Assert.ThrowsAsync<ManagementException>(() => service.Delete(admin, catalog.Id, item.Id, item.Version, default))).Status);
            vehicle.BrandId = item.Id; db.Add(vehicle); await db.SaveChangesAsync();
            Assert.Equal(409, (await Assert.ThrowsAsync<ManagementException>(() => service.Delete(admin, catalog.Id, item.Id, updated.Version, default))).Status);
            Assert.Equal(403, (await Assert.ThrowsAsync<ManagementException>(() => service.Delete(int.MaxValue, catalog.Id, item.Id, updated.Version, default))).Status);
            await db.Vehicles.Where(v => v.Id == vehicle.Id).ExecuteDeleteAsync();
            await service.Delete(admin, catalog.Id, item.Id, updated.Version, default);
            Assert.Empty(await service.List(admin, catalog.Id, default));
        }
        finally
        {
            await db.Vehicles.Where(v => v.Id == vehicle.Id).ExecuteDeleteAsync();
            await db.Catalogs.Where(c => c.CatalogNameId == catalog.Id).ExecuteDeleteAsync();
            await db.CatalogNames.Where(c => c.Id == catalog.Id).ExecuteDeleteAsync();
        }
    }
}
