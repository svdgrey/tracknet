namespace TrackNet.Gps;

public sealed partial class PostgresGpsStore
{
    private static bool InvalidIdentityText(string value) =>
        string.IsNullOrWhiteSpace(value) || value.Length > 200 || value.Any(char.IsControl);

    private static void ValidateIdentity(GpsIdentity identity)
    {
        if (InvalidIdentityText(identity.Value))
        {
            throw new InvalidDataException("Invalid device identity.");
        }
    }

    private static void ValidateDeviceDetails(GpsDeviceDetails details)
    {
        if (string.IsNullOrWhiteSpace(details.Manufacturer))
        {
            throw new InvalidDataException("Missing manufacturer.");
        }
        foreach (var value in new[] { details.Manufacturer, details.DeviceName, details.FirmwareVersion, details.PreviousDeviceName })
        {
            if (value != null && InvalidIdentityText(value))
            {
                throw new InvalidDataException("Invalid device details.");
            }
        }
    }

    private static void ValidateRegistrationIdentity(
        GpsIdentity identity, GpsDeviceDetails details, string? serial, string? imei)
    {
        var invalidSerial = serial != null && InvalidIdentityText(serial);
        var invalidImei = imei != null && (imei.Length != 15 || imei.Any(c => c is < '0' or > '9'));
        var serialIdentityMismatch = identity.Kind == IdentityKind.SerialNumber
            && (serial == null || details.DeviceName == null || identity.Value != serial
                || identity.Manufacturer != details.Manufacturer || identity.DeviceName != details.DeviceName);
        var imeiIdentityMismatch = identity.Kind == IdentityKind.Imei && identity.Value != imei;
        if (invalidSerial || invalidImei || serialIdentityMismatch || imeiIdentityMismatch)
        {
            throw new InvalidDataException("Invalid registration identity.");
        }
    }

    public static void Validate(GpsRecord record)
    {
        if (record.Time < new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero)
            || record.Time > DateTimeOffset.UtcNow.AddDays(1)
            || record.Latitude is < -90 or > 90
            || record.Longitude is < -180 or > 180
            || record.Direction is < 0 or > 360
            || record.Speed is < 0 or > 65535
            || record.Satellites is < 0 or > 255
            || record.DistanceMeters is < 0)
        {
            throw new InvalidDataException("Invalid GPS record.");
        }
        if (record.Telemetry is { } telemetry)
        {
            ValidateTelemetry(telemetry);
        }
    }

    private static void ValidateTelemetry(GpsTelemetry telemetry)
    {
        if (string.IsNullOrEmpty(telemetry.Source) || telemetry.Source.Length > 64
            || telemetry.Source.Any(c => !(c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_'))
            || telemetry.EventId is < 0 or > 65535 || telemetry.Priority is < 0 or > 2
            || telemetry.Values == null || telemetry.Values.Count > 65535)
        {
            throw new InvalidDataException("Invalid telemetry metadata.");
        }

        var ids = new HashSet<int>();
        var bytes = 0;
        foreach (var value in telemetry.Values)
        {
            if (value == null || value.Id is < 0 or > 65535 || !ids.Add(value.Id)
                || value.Hex == null || value.Hex.Length % 2 != 0 || value.Hex.Length > 131072
                || value.Hex.Any(c => !Uri.IsHexDigit(c)))
            {
                throw new InvalidDataException("Invalid IO value.");
            }
            bytes += value.Hex.Length / 2;
            if (bytes > 65536)
            {
                throw new InvalidDataException("IO data exceeds record limit.");
            }
        }
    }

    public static int Distance(decimal lat1, decimal lon1, decimal lat2, decimal lon2)
    {
        const double radians = Math.PI / 180;
        var haversine = Math.Pow(Math.Sin((double)(lat2 - lat1) * radians / 2), 2)
            + Math.Cos((double)lat1 * radians) * Math.Cos((double)lat2 * radians)
            * Math.Pow(Math.Sin((double)(lon2 - lon1) * radians / 2), 2);
        return (int)Math.Round(6371000 * 2 * Math.Asin(Math.Sqrt(Math.Clamp(haversine, 0, 1))));
    }
}
