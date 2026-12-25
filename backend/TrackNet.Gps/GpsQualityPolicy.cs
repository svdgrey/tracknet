using Microsoft.Extensions.Configuration;
using System.Globalization;
using TrackNet.Data;

namespace TrackNet.Gps;

public enum FutureGpsPolicy { Discard, ServerTime }

public sealed class GpsQualityOptions
{
    public FutureGpsPolicy FuturePolicy { get; set; } = FutureGpsPolicy.Discard;
    public int MaxFutureSeconds { get; set; } = 60;
    public int? MaxSpeedKmh { get; set; }
    public bool AntiSpoofEnabled { get; set; } = true;
    public AntiSpoofLimits AntiSpoof { get; set; } = new();
    public bool UkraineOnly { get; set; } = true;
    public GpsTrackGap TrackGap { get; private set; } = GpsTrackGap.Default;
    public GpsHabitatArea HabitatArea { get; set; } = new();

    public static GpsQualityOptions Read(IConfiguration configuration)
    {
        var options = configuration.GetSection("Gps:Quality").Get<GpsQualityOptions>() ?? new();
        options.TrackGap = GpsTrackGap.Read(configuration);
        options.Validate();
        return options;
    }

    public void Validate()
    {
        if (!Enum.IsDefined(FuturePolicy))
            throw new InvalidOperationException("Gps:Quality:FuturePolicy must be Discard or ServerTime.");
        if (MaxFutureSeconds is < 0 or > 86400 || MaxSpeedKmh is < 1 or > 65535)
            throw new InvalidOperationException("Invalid Gps:Quality time/speed limits.");
        HabitatArea.Validate();
        _ = new GpsAntiSpoof(AntiSpoof);
    }
}

public sealed class GpsHabitatArea
{
    public bool Enabled { get; set; }
    public string? TopLeft { get; set; }
    public string? BottomRight { get; set; }
    private decimal south, north, west, east;

    internal decimal MinimumLatitude => Enabled ? south : -90;
    internal decimal MaximumLatitude => Enabled ? north : 90;
    internal decimal MinimumLongitude => Enabled ? west : -180;
    internal decimal MaximumLongitude => Enabled ? east : 180;

    public void Validate()
    {
        if (!Enabled) return;
        (north, west) = Corner(TopLeft);
        (south, east) = Corner(BottomRight);
        if (south >= north || west >= east)
            throw new InvalidOperationException("Gps:Quality:HabitatArea requires a top-left and bottom-right corner (latitude,longitude).");
    }

    public bool Contains(decimal latitude, decimal longitude) => !Enabled
        || (latitude >= south && latitude <= north && longitude >= west && longitude <= east);

    private static (decimal Latitude, decimal Longitude) Corner(string? text)
    {
        var parts = text?.Split(',', StringSplitOptions.TrimEntries);
        if (parts?.Length != 2
            || !decimal.TryParse(parts[0], NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var latitude)
            || !decimal.TryParse(parts[1], NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var longitude)
            || latitude is < -90 or > 90 || longitude is < -180 or > 180)
            throw new InvalidOperationException("GPS habitat corner must contain latitude,longitude with a decimal point.");
        return (latitude, longitude);
    }
}

/// <summary>Navigation quality does not determine whether device telemetry is accepted.</summary>
public sealed class GpsQualityPolicy
{
    private readonly GpsQualityOptions options;

    public GpsQualityPolicy(GpsQualityOptions? options = null)
    {
        this.options = options ?? new();
        this.options.Validate();
    }

    public bool ShouldDiscard(GpsRecord record, DateTimeOffset receivedAt) =>
        options.FuturePolicy == FutureGpsPolicy.Discard && record.Time > receivedAt.AddSeconds(options.MaxFutureSeconds);

    public string? CoordinateError(decimal latitude, decimal longitude)
    {
        if (latitude is < -90 or > 90 || longitude is < -180 or > 180) return "coordinate-range";
        if (latitude == 0 && longitude == 0) return "zero-position";
        if (options.UkraineOnly && !UkraineBoundary.Contains(latitude, longitude)) return "outside-ukraine";
        return options.HabitatArea.Contains(latitude, longitude) ? null : "outside-habitat";
    }

    public GpsRecord Evaluate(GpsRecord record, DateTimeOffset receivedAt)
    {
        var reasons = new List<string>();
        var future = record.Time > receivedAt.AddSeconds(options.MaxFutureSeconds);
        if (record.Time < new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero) || future)
            reasons.Add("device-time");
        if (CoordinateError(record.Latitude, record.Longitude) is { } error) reasons.Add(error);
        if (record.Satellites is < 1 or > 255) reasons.Add("satellites");
        if (record.Direction < 0) reasons.Add("direction");
        if (record.Speed is null or < 0 or > 65535 || (options.MaxSpeedKmh is int max && record.Speed > max)) reasons.Add("speed");
        if (record.DistanceMeters is < 0) reasons.Add("distance");
        // Subtract full turns while preserving the valid 360° endpoint and raw diagnostics.
        var normalized = record.Direction > 360
            ? record with { Direction = (record.Direction - 1) % 360 + 1 }
            : record;
        if (reasons.Count == 0) return normalized;

        if (future && options.FuturePolicy == FutureGpsPolicy.ServerTime && reasons.Count == 1)
            return normalized with
            {
                Time = receivedAt,
                Quality = new(true, reasons.ToArray(), record.Time, record.Latitude, record.Longitude,
                    record.Direction, record.Satellites, record.Speed, record.DistanceMeters)
            };

        return record with
        {
            Time = receivedAt, Latitude = 0, Longitude = 0, Speed = null,
            Direction = 0, Satellites = 0, DistanceMeters = 0,
            Quality = new(false, reasons.ToArray(), record.Time, record.Latitude, record.Longitude,
                record.Direction, record.Satellites, record.Speed, record.DistanceMeters)
        };
    }
}
