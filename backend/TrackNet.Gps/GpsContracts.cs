namespace TrackNet.Gps;

public enum IdentityKind { Imei, SerialNumber }
public sealed record GpsIdentity(IdentityKind Kind, string Value, string? Manufacturer = null, string? DeviceName = null);
public sealed record GpsDeviceDetails(string Manufacturer, string? DeviceName, string? FirmwareVersion, string? SerialNumber = null, string? Imei = null, bool PreserveKnownDeviceName = false)
{
    // Explicit previous formatting of this same model; only the protocol driver supplies it.
    public string? PreviousDeviceName { get; init; }
}
public sealed record GpsDevice(GpsIdentity Identity, int ModuleId, int? VehicleId);
public sealed record GpsRecord(DateTimeOffset Time, decimal Latitude, decimal Longitude, int Direction, int Satellites, int? Speed,
    int? DistanceMeters = null, GpsTelemetry? Telemetry = null, GpsLegacyInputs? LegacyInputs = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public GpsQuality? Quality { get; init; }
}
// Raw navigation remains available even when it must not be used for maps or mileage.
public sealed record GpsQuality(bool CoordinatesValid, string[] Reasons, DateTimeOffset DeviceTime,
    decimal Latitude, decimal Longitude, int Direction, int Satellites, int? Speed, int? DistanceMeters);
public sealed record GpsLegacyInputs(ushort State, byte Mask, byte Inputs, byte Outputs, byte Analog1, byte Analog2, byte Analog3);
// Raw hexadecimal values retain byte width, signed representation and vendor-specific data.
public sealed record GpsIoValue(int Id, string Hex);
public sealed record GpsTelemetry(string Source, int EventId, int Priority, int Altitude, IReadOnlyList<GpsIoValue> Values);
// Module registration is shared by GPS receivers and non-GPS controllers.
public enum DeviceRegistrationScope { Vehicles, AllModules }
public interface IDeviceRegistry
{
    Task<GpsDevice?> Resolve(GpsIdentity identity, CancellationToken ct);
    Task<GpsDevice?> Register(GpsIdentity identity, GpsDeviceDetails details, CancellationToken ct) => Resolve(identity, ct);
}
public interface IGpsStore : IDeviceRegistry
{
    Task Save(GpsDevice device, GpsRecord[] records, CancellationToken ct);
    async Task<int> SaveWithCount(GpsDevice device, GpsRecord[] records, CancellationToken ct, GpsReception? reception = null)
    {
        await Save(device, records, ct);
        return records.Length;
    }
}
