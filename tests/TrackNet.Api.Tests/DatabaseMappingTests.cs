using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;
using TrackNet.Data;
using TrackNet.Data.Entities;
using Xunit;

namespace TrackNet.Api.Tests;

public sealed class DatabaseMappingTests
{
    [Fact]
    public void LegacyMappingDoesNotIntroduceInheritanceOrWritableKeylessLinks()
    {
        using var db = new TrackNetDbContext(new DbContextOptionsBuilder<TrackNetDbContext>()
            .UseNpgsql("Host=localhost;Database=model_only").Options);
        var vehicle = db.Model.FindEntityType(typeof(Vehicle))!;
        Assert.Equal("vehicle", vehicle.GetTableName());
        Assert.Equal("public", vehicle.GetSchema());
        Assert.Null(vehicle.BaseType);
        Assert.Equal(nameof(Vehicle.Id), Assert.Single(vehicle.FindPrimaryKey()!.Properties).Name);
        Assert.Contains("mobile_id_seq", vehicle.FindProperty(nameof(Vehicle.Id))!.GetDefaultValueSql());
        Assert.Equal("timestamp(0) without time zone", vehicle.FindProperty(nameof(Vehicle.LatestPosTime))!.GetColumnType());
        Assert.Null(db.Model.FindEntityType(typeof(VehicleGroupLink))!.FindPrimaryKey());
        Assert.Null(db.Model.FindEntityType(typeof(VehicleGroupVisibility))!.FindPrimaryKey());
        Assert.Null(db.Model.FindEntityType(typeof(VehicleVisibility))!.FindPrimaryKey());
        Assert.All(db.GetService<IDesignTimeModel>().Model.GetEntityTypes(), entity => Assert.True(entity.IsTableExcludedFromMigrations()));
        Assert.DoesNotContain(db.Model.GetEntityTypes(), entity => entity.GetTableName() == "position");
    }

    [Theory]
    [InlineData(0, 1, 100)]
    [InlineData(1, 0, 100)]
    [InlineData(1, 32, 100)]
    [InlineData(1, 1, 10001)]
    public async Task HistoryRejectsInvalidOrUnboundedRequests(int mobile, int days, int limit)
    {
        await using var source = NpgsqlDataSource.Create("Host=localhost;Database=never_opened");
        var from = new DateTime(2024, 1, 1);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            new PositionReader(source).ReadAsync(mobile, from, from.AddDays(days), limit));
    }

    [Fact]
    public async Task HistoryRejectsImplicitTimezoneConversion()
    {
        await using var source = NpgsqlDataSource.Create("Host=localhost;Database=never_opened");
        await Assert.ThrowsAsync<ArgumentException>(() => new PositionReader(source)
            .ReadAsync(1, DateTime.UtcNow, DateTime.UtcNow.AddHours(1)));
    }
}
