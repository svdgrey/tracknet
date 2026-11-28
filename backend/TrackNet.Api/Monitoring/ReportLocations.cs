using System.Globalization;
using TrackNet.Api.SavedRoutes;

namespace TrackNet.Api.Monitoring;

// Per-report cache and budget. Coordinates remain usable when the local geocoder has no address.
public sealed class ReportLocations(NominatimClient geocoder)
{
    private readonly Dictionary<string, string> cache = [];
    private bool unavailable;
    public async Task<string> Resolve(string coordinates, CancellationToken ct)
    {
        if (cache.TryGetValue(coordinates, out var cached)) return cached;
        var parts = coordinates.Split(',');
        if (unavailable || cache.Count >= 100 || parts.Length != 2 ||
            !decimal.TryParse(parts[0], NumberStyles.Number, CultureInfo.InvariantCulture, out var lat) ||
            !decimal.TryParse(parts[1], NumberStyles.Number, CultureInfo.InvariantCulture, out var lon)) return coordinates;
        var address = await geocoder.Reverse(lat, lon, ct);
        if (address == null) unavailable = true;
        return cache[coordinates] = address == null ? coordinates : $"{address} ({coordinates})";
    }
}
