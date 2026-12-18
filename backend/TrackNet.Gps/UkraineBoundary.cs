using System.Globalization;

namespace TrackNet.Gps;

// geoBoundaries UKR-ADM0-60985579, © OpenStreetMap contributors (ODbL).
// See Ukraine.md for provenance. Index edges by latitude for streaming GPS checks.
internal static class UkraineBoundary
{
    private readonly record struct Edge(decimal X, decimal Y, decimal X2, decimal Y2);
    private static readonly Dictionary<int, List<Edge>> Bands = Load();

    private static Dictionary<int, List<Edge>> Load()
    {
        using var reader = new StreamReader(typeof(UkraineBoundary).Assembly
            .GetManifestResourceStream("TrackNet.Gps.Ukraine.csv")!);
        var bands = new Dictionary<int, List<Edge>>();
        (decimal X, decimal Y)? first = null, previous = null;
        while (reader.ReadLine() is { } line)
        {
            var pair = line.Split(',');
            var x = decimal.Parse(pair[0], CultureInfo.InvariantCulture);
            var y = decimal.Parse(pair[1], CultureInfo.InvariantCulture);
            if (previous is { } p)
            {
                var edge = new Edge(p.X, p.Y, x, y);
                for (int i = (int)(Math.Min(p.Y, y) * 100); i <= (int)(Math.Max(p.Y, y) * 100); i++)
                {
                    if (!bands.TryGetValue(i, out var list)) bands[i] = list = [];
                    list.Add(edge);
                }
            }
            first ??= (x, y);
            previous = (x, y);
        }
        if (first == null || first != previous) throw new InvalidDataException("Ukraine boundary is not closed.");
        return bands;
    }

    public static bool Contains(decimal latitude, decimal longitude)
    {
        if (!Bands.TryGetValue((int)(latitude * 100), out var edges)) return false;
        bool inside = false;
        foreach (var e in edges)
        {
            if (latitude < Math.Min(e.Y, e.Y2) || latitude > Math.Max(e.Y, e.Y2)) continue;
            var cross = (e.X2 - e.X) * (latitude - e.Y) - (e.Y2 - e.Y) * (longitude - e.X);
            if (cross == 0 && longitude >= Math.Min(e.X, e.X2) && longitude <= Math.Max(e.X, e.X2))
                return true;
            if ((e.Y > latitude) != (e.Y2 > latitude) && (cross > 0) == (e.Y2 > e.Y))
                inside = !inside;
        }
        return inside;
    }
}
