using Microsoft.Extensions.Configuration;

namespace TrackNet.Data;

public sealed class GpsTrackGap
{
    public static GpsTrackGap Default { get; } = new(60);
    public TimeSpan Limit { get; }

    public GpsTrackGap(int minutes)
    {
        if (minutes <= 0) throw new ArgumentOutOfRangeException(nameof(minutes), "Gps:TrackGapMinutes must be positive.");
        Limit = TimeSpan.FromMinutes(minutes);
    }

    public static GpsTrackGap Read(IConfiguration configuration) =>
        configuration.GetValue<int?>("Gps:TrackGapMinutes") is int minutes ? new(minutes) : Default;

    public bool Connects(DateTime previous, DateTime current) => current > previous && current - previous <= Limit;

    public static double DistanceMeters(decimal lat1, decimal lon1, decimal lat2, decimal lon2)
    {
        const double radians = Math.PI / 180;
        var haversine = Math.Pow(Math.Sin((double)(lat2 - lat1) * radians / 2), 2)
            + Math.Cos((double)lat1 * radians) * Math.Cos((double)lat2 * radians)
            * Math.Pow(Math.Sin((double)(lon2 - lon1) * radians / 2), 2);
        return 6371000 * 2 * Math.Asin(Math.Sqrt(Math.Clamp(haversine, 0, 1)));
    }
}
