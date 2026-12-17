using Microsoft.EntityFrameworkCore;
using TrackNet.Api.Vehicles;
using TrackNet.Data;
using TrackNet.Api.Monitoring;
using Xunit;

namespace TrackNet.Api.Tests;

public sealed class VehicleTreeLabelTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void VehicleTreeProjectionTranslatesForReportsAndMonitoring(bool includeModule)
    {
        using var db = new TrackNetDbContext(new DbContextOptionsBuilder<TrackNetDbContext>()
            .UseNpgsql("Host=localhost;Database=unused").Options);
        var query = VehicleTreeLabel.Rows(new VehicleReader(db).VisibleVehicles(1), includeModule);
        var report = query.Select(row => new { row.Vehicle.Id, row.Vehicle.Name, row.Vehicle.LicenseNo, row.Values }).ToQueryString();
        var monitoring = query.Select(row => new { row.Vehicle.Id, row.Vehicle.Latitude, row.Vehicle.Module!.UpdateTime, row.Values }).ToQueryString();
        foreach (var sql in new[] { report, monitoring })
        {
            Assert.Contains("vehicle_visibility", sql);
            Assert.Equal(includeModule, sql.Contains("serial_no"));
        }
    }

    [Fact]
    public void LegacyFieldsAreCaseInsensitiveAndRepeatable()
    {
        string?[] values = ["Truck", "IMEI", "2000", "VIN", "AA1234", "Driver", "Phone", "Brand", "Type", "Dept", "Area", "Color", "Motorcade"];
        Assert.Equal("Truck/Truck/IMEI/2000/VIN/AA1234/Driver/Phone/Brand/Type/Dept/Area/Color/Motorcade",
            VehicleTreeLabel.Format("{name}/{NAME}/{Module}/{Year}/{Vincode}/{License}/{DriverName}/{DriverPhone}/{Brand}/{Type}/{Dept}/{Area}/{Color}/{MotorCade}", values));
        Assert.Equal("Truck", VehicleTreeLabel.Format(null, values));
        Assert.Equal("Truck", VehicleTreeLabel.Format("", values));
    }
    [Fact]
    public void MissingFieldsAndLiteralValuesDoNotBecomeTemplateInstructions()
    {
        Assert.Equal("{License} $& /  / {Unknown}", VehicleTreeLabel.Format("{Name} / {Module} / {Unknown}", ["{License} $&", null]));
    }
}
