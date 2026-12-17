using Microsoft.EntityFrameworkCore;
using TrackNet.Api.Catalogs;
using TrackNet.Api.Vehicles;
using TrackNet.Data;
using TrackNet.Data.Entities;
using Xunit;

namespace TrackNet.Api.Tests;

[Collection("Database")]
public sealed class TagSearchTests
{
    [ManagementDatabaseFact]
    public async Task SuggestionsOnlyExposeReferencedVisibleCatalogsAndRespectRevocation()
    {
        await using var db = new TrackNetDbContext(new DbContextOptionsBuilder<TrackNetDbContext>()
            .UseNpgsql(Environment.GetEnvironmentVariable("TRACKNET_TEST_CONNECTION")).Options);
        await using var transaction = await db.Database.BeginTransactionAsync();
        var prefix = "tag-" + Guid.NewGuid().ToString("N");
        var kind = new CatalogName { Id = -Random.Shared.Next(1,int.MaxValue), Name = prefix, LocalizedName = "Марка авто", Locale = "uk" };
        var visible = new Catalog { CatalogName = kind, Value = prefix + " Видимий" };
        var hidden = new Catalog { CatalogName = kind, Value = prefix + " Прихований" };
        var unused = new Catalog { CatalogName = kind, Value = prefix + " Невикористаний" };
        var group = new UserGroup { Name = prefix, Rights = "{}", System = false };
        db.AddRange(visible, hidden, unused, group); await db.SaveChangesAsync();
        var actor = new Principal { Username = prefix, Password = "!oidc:test", Firstname = "Test", Lastname = "Test", Email = "", Enabled = true,
            GroupId = group.Id, AuthorityId = await db.UserAuthorities.Select(a => a.Id).FirstAsync() };
        var car = new Vehicle { Name = prefix, ImageId = 1, BrandId = visible.Id };
        var secret = new Vehicle { Name = prefix + "secret", ImageId = 1, BrandId = hidden.Id };
        db.AddRange(actor, car, secret); await db.SaveChangesAsync();
        var search = new TagSearch(db, new VehicleReader(db));
        Assert.Empty(await search.Suggest(actor.Id, prefix, default));
        await db.Database.ExecuteSqlAsync($"INSERT INTO public.vehicle_visibility(user_id, vehicle_id) VALUES ({actor.Id}, {car.Id})");
        var rows = new VehicleReader(db).VisibleVehicles(actor.Id);
        var option = Assert.Single(await VehicleReader.Options(rows, true, default));
        Assert.Equal(car.Id, option.Id);
        Assert.Contains(visible.Value, option.SearchValues!);
        Assert.Null(Assert.Single(await VehicleReader.Options(rows, false, default)).SearchValues);
        var suggestion = Assert.Single(await search.Suggest(actor.Id, prefix.ToUpperInvariant(), default));
        Assert.Equal(visible.Value, suggestion.Value); Assert.Equal("Марка авто: " + visible.Value, suggestion.Display);
        Assert.Empty(await search.Suggest(actor.Id, "%_", default)); // Wildcards are literal text.
        Assert.Empty(await search.Suggest(actor.Id, " ", default));
        await Assert.ThrowsAsync<TrackNet.Api.Users.ManagementException>(() => search.Suggest(actor.Id, new string('x',201), default));
        await db.Database.ExecuteSqlAsync($"DELETE FROM public.vehicle_visibility WHERE user_id = {actor.Id}");
        Assert.Empty(await search.Suggest(actor.Id, prefix, default));
        await transaction.RollbackAsync();
    }
}
