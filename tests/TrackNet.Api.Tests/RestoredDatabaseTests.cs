using Microsoft.EntityFrameworkCore;
using Npgsql;
using TrackNet.Data;
using Xunit;

namespace TrackNet.Api.Tests;

public sealed class RestoredDatabaseFactAttribute : FactAttribute
{
    public RestoredDatabaseFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TRACKNET_TEST_CONNECTION")))
            Skip = "Run scripts/Test-Database.ps1 against the restored Aspire container.";
    }
}

[Collection("Database")]
public sealed class RestoredDatabaseTests
{
    private static NpgsqlDataSource CreateSource()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("TRACKNET_TEST_CONNECTION"))
        {
            Options = "-c default_transaction_read_only=on"
        };
        return NpgsqlDataSource.Create(connection.ConnectionString);
    }

    [RestoredDatabaseFact]
    public async Task AllMappedTablesAndVehicleRelationsCanBeRead()
    {
        await using var source = CreateSource();
        await using var db = new TrackNetDbContext(new DbContextOptionsBuilder<TrackNetDbContext>().UseNpgsql(source).Options);
        // Materialize complete entities to exercise all mapped columns, nullability and types.
        var vehicles = await db.Vehicles.AsNoTracking().Include(v => v.Module).Include(v => v.Brand)
            .Include(v => v.Type).Include(v => v.Area).Include(v => v.Color).Include(v => v.Dept)
            .Include(v => v.Motorcade).Include(v => v.ImageView).OrderBy(v => v.Id).Take(100).ToListAsync();
        Assert.NotEmpty(vehicles);
        Assert.All(vehicles.Where(v => v.LatestPosTime.HasValue),
            v => Assert.Equal(DateTimeKind.Unspecified, v.LatestPosTime!.Value.Kind));
        await db.Modules.AsNoTracking().Take(1).ToListAsync();
        await db.Catalogs.AsNoTracking().Include(c => c.CatalogName).Take(1).ToListAsync();
        await db.CatalogNames.AsNoTracking().Take(1).ToListAsync();
        await db.Geozones.AsNoTracking().Take(1).ToListAsync();
        await db.Images.AsNoTracking().Take(1).ToListAsync();
        await db.Principals.AsNoTracking().Include(p => p.Group).Include(p => p.Authority).Take(1).ToListAsync();
        await db.UserAuthorities.AsNoTracking().Take(1).ToListAsync();
        await db.UserGroups.AsNoTracking().Take(1).ToListAsync();
        await db.Routes.AsNoTracking().Take(1).ToListAsync();
        await db.VehicleGroups.AsNoTracking().Take(1).ToListAsync();
        await db.VehicleGroupLinks.Take(1).ToListAsync();
        await db.VehicleGroupVisibilities.Take(1).ToListAsync();
        await db.VehicleVisibilities.Take(1).ToListAsync();

        await using var count = source.CreateCommand("SELECT count(*) FROM public.vehicle");
        Assert.Equal((long)(await count.ExecuteScalarAsync())!, await db.Vehicles.LongCountAsync());
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [RestoredDatabaseFact]
    public async Task HistoryReadsInheritedRowsWithExactTimeAndExclusiveEnd()
    {
        await using var source = CreateSource();
        await using var sample = source.CreateCommand("SELECT mobile_id, time FROM public.position LIMIT 1");
        int mobile;
        DateTime time;
        await using (var reader = await sample.ExecuteReaderAsync())
        {
            Assert.True(await reader.ReadAsync());
            mobile = reader.GetInt32(0);
            time = reader.GetDateTime(1);
        }
        var history = new PositionReader(source);
        var page = await history.ReadAsync(mobile, time, time.AddSeconds(1), 100);
        Assert.Contains(page.Points, point => point.MobileId == mobile && point.Time == time);
        Assert.All(page.Points, point => Assert.Equal(DateTimeKind.Unspecified, point.Time.Kind));
        var previous = await history.ReadAsync(mobile, time.AddSeconds(-1), time, 100);
        Assert.DoesNotContain(previous.Points, point => point.Time == time);

        var limited = await history.ReadAsync(mobile, time, time.AddDays(1), 1);
        await using var expected = source.CreateCommand("SELECT count(*) FROM (SELECT 1 FROM public.position WHERE mobile_id=$1 AND time >= $2 AND time < $3 LIMIT 2) p");
        expected.Parameters.AddWithValue(mobile);
        expected.Parameters.AddWithValue(time);
        expected.Parameters.AddWithValue(time.AddDays(1));
        var count = (long)(await expected.ExecuteScalarAsync())!;
        Assert.Single(limited.Points);
        Assert.Equal(count > 1, limited.HasMore);
    }
}
