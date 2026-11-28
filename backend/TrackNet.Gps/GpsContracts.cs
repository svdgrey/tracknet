namespace TrackNet.Gps;

public enum IdentityKind { Imei, SerialNumber }
public sealed record GpsIdentity(IdentityKind Kind, string Value);
public sealed record GpsDevice(GpsIdentity Identity, int ModuleId, int VehicleId);
public sealed record GpsRecord(DateTimeOffset Time, decimal Latitude, decimal Longitude, int Direction, int Satellites, int? Speed,
    int? DistanceMeters = null);
public interface IGpsStore
{
    Task<GpsDevice?> Resolve(GpsIdentity identity, CancellationToken ct);
    Task Save(GpsDevice device, GpsRecord[] records, CancellationToken ct);
}
