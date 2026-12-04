using System.Globalization;
using TrackNet.Api.Users;

namespace TrackNet.Api.Monitoring;

public sealed record TripSummaryRow(ReportVehicle Vehicle, DateTime WindowFrom, DateTime WindowUntil,
    DateTime? Begin, DateTime? End, string BeginLocation, string EndLocation, long DistanceMeters,
    decimal? BeginLatitude=null,decimal? BeginLongitude=null,decimal? EndLatitude=null,decimal? EndLongitude=null,
    string? BeginCity=null,string? BeginRoad=null,string? BeginHouse=null,string? EndCity=null,string? EndRoad=null,string? EndHouse=null);

public static class TripSummary
{
    // Stored legacy schedules use HH:mm-HH:mm[+days]. A missing schedule means the whole day.
    public static (DateTime From, DateTime Until) Window(DateTime day, string? schedule)
    {
        if (string.IsNullOrWhiteSpace(schedule)) return (day, day.AddDays(1));
        var parts = schedule.Trim().Split('-');
        if (parts.Length != 2) throw Invalid();
        var end = parts[1].Split('+');
        if (end.Length > 2 || !TimeOnly.TryParseExact(parts[0].Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var startTime)
            || !TimeOnly.TryParseExact(end[0].Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var endTime)) throw Invalid();
        var days = 0;
        if (end.Length == 2 && (!int.TryParse(end[1], out days) || days is < 0 or > 7)) throw Invalid();
        if (end.Length == 1 && endTime < startTime) days = 1;
        try
        {
            var from = day.Add(startTime.ToTimeSpan()); var until = day.AddDays(days).Add(endTime.ToTimeSpan());
            if (until <= from || until - from > TimeSpan.FromDays(7)) throw Invalid();
            return (from, until);
        }
        catch (ArgumentOutOfRangeException) { throw Invalid(); }
    }
    private static ManagementException Invalid() => new(422, "Некоректний робочий графік транспорту. Використовуйте HH:mm-HH:mm або HH:mm-HH:mm+1 (до 7 днів).");
    public static TripSummaryRow Analyze(ReportVehicle vehicle, HistoryResult data, DateTime from, DateTime until)
    {
        var first = data.Trips.FirstOrDefault()?.Points.FirstOrDefault();
        var last = data.Trips.LastOrDefault()?.Points.LastOrDefault();
        static string Location(HistoryCoordinate? point) => point == null ? "Немає поїздок" : FormattableString.Invariant($"{point.Latitude:0.######}, {point.Longitude:0.######}");
        return new(vehicle, from, until, first?.Time, last?.Time, Location(first), Location(last), data.DistanceMeters);
    }
}
