using TrackNet.Api.Monitoring;
using Xunit;

namespace TrackNet.Api.Tests;

public sealed class VehicleTreeLabelTests
{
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
