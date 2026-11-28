using TrackNet.Api.Users;

namespace TrackNet.Api.Monitoring;

public sealed record FuelEvent(string Kind, DateTime Begin, DateTime End, DateTime ConfirmedAt, decimal BeforeLitres, decimal AfterLitres, decimal Litres);

public static class FuelEvents
{
    public static void Validate(decimal minimum)
    {
        if (minimum is < 1 or > 10000 || decimal.Round(minimum,3) != minimum)
            throw new ManagementException(400, "Поріг зміни — від 1 до 10000 л, до 3 десяткових знаків.");
    }
    public static FuelEvent[] Detect(IReadOnlyList<FuelHistoryPoint> points, decimal minimum = 20)
    {
        Validate(minimum);
        // Non-overlapping stable windows on each side prevent a single spike being called a fill/drain.
        var tolerance = Math.Min(1m, minimum / 5);
        var events = new List<FuelEvent>();
        var window = new Queue<FuelHistoryPoint>(3);
        FuelHistoryPoint? previous = null;
        (DateTime End, decimal Level)? baseline = null;
        foreach (var point in points)
        {
            if (point.Litres == null || point.Status != "ok" || (previous != null && (point.Time <= previous.Time || point.Time - previous.Time > TimeSpan.FromMinutes(15))))
            {
                window.Clear(); baseline = null;
                if (point.Litres == null || point.Status != "ok") { previous = null; continue; }
            }
            previous = point;
            window.Enqueue(point); if (window.Count > 3) window.Dequeue();
            if (window.Count < 3) continue;
            var first = window.Peek();
            if (baseline.HasValue && first.Time - baseline.Value.End > TimeSpan.FromMinutes(15)) baseline = null;
            var levels = window.Select(p => p.Litres!.Value).Order().ToArray();
            if (levels[2] - levels[0] > tolerance || point.Time - first.Time > TimeSpan.FromMinutes(15)) continue;
            if (baseline is { } before)
            {
                if (first.Time <= before.End) continue;
                var delta = levels[1] - before.Level;
                if (Math.Abs(delta) >= minimum)
                    events.Add(new(delta > 0 ? "refuel" : "drain", before.End, first.Time, point.Time, before.Level, levels[1], Math.Abs(delta)));
            }
            baseline = (point.Time, levels[1]);
        }
        return events.ToArray();
    }
}
