using System.Globalization;
using Microsoft.EntityFrameworkCore;
using TrackNet.Api.Users;
using TrackNet.Api.Vehicles;
using TrackNet.Data;

namespace TrackNet.Api.Monitoring;

public sealed record HistoryCoordinate(DateTime Time, decimal Latitude, decimal Longitude, int? Speed);
public sealed record HistoryTrip(int Id, DateTime Begin, DateTime End, bool EndedWithStop, long DurationSeconds, long? StopBeforeSeconds, long DistanceMeters, HistoryCoordinate[] Points, long? EstimatedStopBeforeSeconds = null);
public sealed record HistoryResult(int PointCount, int InvalidPointCount, int GapCount, long DistanceMeters, HistoryTrip[] Trips, HistoryCoordinate[][] Tracks);

public sealed class HistoryReader(VehicleReader visibility, PositionReader positions, GpsTrackGap? trackGap = null)
{
    public static (DateTime From, DateTime Until) Range(string from, string to)
    {
        if (!DateOnly.TryParseExact(from, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var first) ||
            !DateOnly.TryParseExact(to, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var last) ||
            last < first || last.DayNumber - first.DayNumber >= 31 || last == DateOnly.MaxValue)
            throw new ManagementException(400, "Оберіть день або період від 1 до 31 дня.");
        return (first.ToDateTime(TimeOnly.MinValue), last.AddDays(1).ToDateTime(TimeOnly.MinValue));
    }
    public static (DateTime From, DateTime Until) TimedRange(string from, string to, string? fromTime, string? toTime)
    {
        var dates = Range(from, to);
        if (!TimeOnly.TryParseExact(fromTime ?? "00:00", "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start) ||
            !TimeOnly.TryParseExact(toTime ?? "23:59", "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end))
            throw new ManagementException(400, "Вкажіть час у форматі ГГ:ХХ.");
        var first = dates.From.Add(start.ToTimeSpan());
        var last = dates.Until.AddDays(-1).Add(end.ToTimeSpan());
        if (last < first) throw new ManagementException(400, "Кінець періоду не може бути раніше початку.");
        // The selected final minute is inclusive; the database upper bound is exclusive.
        return (first, last.AddMinutes(1));
    }
    public async Task<HistoryResult> Read(int actor, int id, string from, string to, CancellationToken ct)
    {
        var range = Range(from, to);
        return await ReadWindow(actor, id, range.From, range.Until, ct);
    }
    public async Task<HistoryResult> ReadWindow(int actor, int id, DateTime from, DateTime until, CancellationToken ct)
    {
        return Analyze(await ReadRawWindow(actor,id,from,until,ct), trackGap);
    }
    public async Task<IReadOnlyList<PositionPoint>> ReadRawWindow(int actor,int id,DateTime from,DateTime until,CancellationToken ct)
    {
        if (!await visibility.VisibleVehicles(actor).AnyAsync(v => v.Id == id, ct)) throw new ManagementException(404, "Транспорт не знайдено або він недоступний.");
        var page = await positions.ReadHistoryAsync(id, from, until, ct);
        if (!await visibility.VisibleVehicles(actor).AnyAsync(v => v.Id == id, ct)) throw new ManagementException(404, "Транспорт більше недоступний.");
        if (page.HasMore) throw new ManagementException(422, "За цей період понад 100 000 позицій. Скоротіть період: неповний трек не відображається.");
        return page.Points;
    }
    public static HistoryResult Analyze(IReadOnlyList<PositionPoint> points, GpsTrackGap? trackGap = null)
    {
        trackGap ??= GpsTrackGap.Default;
        var blocks = new List<(List<PositionPoint> Points, DateTime? EstimatedStopStart)>();
        List<PositionPoint>? block = null;
        DateTime? parkedSince = null;
        var invalid = 0; var gaps = 0;
        foreach (var point in points)
        {
            if (point.Latitude is null or < -90 or > 90 || point.Longitude is null or < -180 or > 180 || point.Speed is null or < 0)
            { invalid++; block = null; parkedSince = null; continue; }
            if (block != null && (point.SegmentStart || !trackGap.Connects(block[^1].Time, point.Time)))
            {
                var last = block[^1];
                // A nearby fix after a silent stop is evidence of parking, not proof of continuity.
                if (point.SegmentStart || point.Time <= last.Time || parkedSince == null ||
                    GpsTrackGap.DistanceMeters(last.Latitude!.Value, last.Longitude!.Value,
                        point.Latitude.Value, point.Longitude.Value) > 100)
                    parkedSince = null;
                gaps++;
                block = null;
            }
            if (block == null) { block = []; blocks.Add((block, parkedSince)); }
            block.Add(point);
            parkedSince = point.Speed <= 4 ? parkedSince ?? point.Time : null;
        }
        var trips = new List<HistoryTrip>();
        static HistoryCoordinate Coordinate(PositionPoint p) => new(p.Time, p.Latitude!.Value, p.Longitude!.Value, p.Speed);
        foreach (var (part, estimatedStopStart) in blocks)
        {
            var runs = new List<(bool Moving, int Start, int End)>();
            var start = 0;
            for (var i = 1; i < part.Count; i++)
                if ((part[i].Speed > 4) != (part[start].Speed > 4)) { runs.Add((part[start].Speed > 4, start, i)); start = i; }
            runs.Add((part[start].Speed > 4, start, part.Count - 1));
            int? tripStart = null; var tripEnd = 0; int? previousEnd = null;
            void Finish()
            {
                if (tripStart is not int begin) return;
                var selected = part.GetRange(begin, tripEnd - begin + 1);
                // distance is the incoming interval in metres; exclude the point before this trip's first interval.
                var distance = selected.Skip(1).Sum(p => (long)Math.Max(0, p.Distance));
                trips.Add(new(trips.Count + 1, part[begin].Time, part[tripEnd].Time, part[tripEnd].Speed <= 4,
                    (long)(part[tripEnd].Time - part[begin].Time).TotalSeconds,
                    previousEnd.HasValue ? (long)(part[begin].Time - part[previousEnd.Value].Time).TotalSeconds :
                        begin > 0 ? (long)(part[begin].Time - part[0].Time).TotalSeconds : null,
                    distance, selected.Select(Coordinate).ToArray(),
                    previousEnd == null && estimatedStopStart is DateTime parked &&
                    !part.Take(begin).Any(p => p.Speed > 4)
                        ? (long)(part[begin].Time - parked).TotalSeconds : null));
                previousEnd = tripEnd; tripStart = null;
            }
            foreach (var run in runs)
            {
                var seconds = (part[run.End].Time - part[run.Start].Time).TotalSeconds;
                if (run.Moving)
                {
                    if (tripStart == null && seconds < 60) continue;
                    tripStart ??= run.Start; tripEnd = run.End;
                }
                else if (seconds > 300) Finish();
            }
            Finish();
        }
        return new(points.Count, invalid, gaps, trips.Sum(t => t.DistanceMeters), trips.ToArray(),
            blocks.Select(b => b.Points.Select(Coordinate).ToArray()).ToArray());
    }
}
