using System.Globalization;
using TrackNet.Api.Users;
using TrackNet.Data;
namespace TrackNet.Api.Monitoring;

public static class LegacyTripAlgorithms
{
    // Preserve boundary samples and repeated samples when short stops merge moving runs.
    // LegendStep.getMilage/getAverageSpeed iterate this exact sequence, not a sliced raw track.
    public static PositionPoint[][] Trips(IReadOnlyList<PositionPoint> points)
    {
        if(points.Any(p=>p.Speed==null))
            return KnownSegments(points).SelectMany(Trips).ToArray();
        var runs=new List<List<PositionPoint>>();List<PositionPoint>? run=null;
        foreach(var point in points){
            if(run==null||(run[0].Speed>4)!=(point.Speed>4)){run?.Add(point);run=[];runs.Add(run);}run.Add(point);
        }
        var trips=new List<List<PositionPoint>>();List<PositionPoint>? active=null;
        foreach(var part in runs){var seconds=(long)(part[^1].Time-part[0].Time).TotalSeconds;
            if(part[0].Speed>4){if(active==null){if(seconds<60)continue;active=part;trips.Add(part);}else active.AddRange(part);}
            else if(seconds>300)active=null;
        }
        return trips.Select(t=>t.ToArray()).ToArray();
    }
    public static IEnumerable<PositionPoint[]> KnownSegments(IReadOnlyList<PositionPoint> points)
    {
        var part = new List<PositionPoint>();
        foreach (var point in points)
        {
            if (point.Speed == null)
            {
                if (part.Count > 0) yield return part.ToArray();
                part.Clear();
            }
            else part.Add(point);
        }
        if (part.Count > 0) yield return part.ToArray();
    }
    // Java's report uses the explicit +N suffix only. An absent schedule selects midnight,
    // not an invented full workday. Returned upper bound is inclusive, as Java BETWEEN.
    public static (DateTime From,DateTime Through) WorkWindow(DateTime day,string? schedule)
    {
        if(string.IsNullOrEmpty(schedule))return(day,day);
        var parts=schedule.Split('-');if(parts.Length!=2)return(day,day);
        var start=TimeOnly.TryParseExact(parts[0],"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out var parsedStart)?parsedStart:TimeOnly.MinValue;
        var endParts=parts[1].Split('+');var end=TimeOnly.TryParseExact(endParts[0],"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out var parsedEnd)?parsedEnd:new TimeOnly(23,59);
        var days=endParts.Length==2&&int.TryParse(endParts[1],out var parsedDays)?parsedDays:0;
        if(days is <0 or >7)throw new ManagementException(422,"Некоректний робочий графік: зміщення дня поза межами 0–7.");
        return(day.Add(start.ToTimeSpan()),day.AddDays(days).Add(end.ToTimeSpan()));
    }
    public static TripSummaryRow Summary(ReportVehicle vehicle,IReadOnlyList<PositionPoint> points,DateTime from,DateTime until,bool daily)
    {
        var selected=daily?points.Where(p=>p.Speed>0).ToArray():points.ToArray();
        var trips=daily?[]:Trips(points);
        var first=daily?selected.FirstOrDefault():trips.FirstOrDefault()?.FirstOrDefault();
        var last=daily?selected.LastOrDefault():trips.LastOrDefault()?.LastOrDefault();
        return new(vehicle,from,until,first?.Time,last?.Time,"","",selected.Sum(p=>(long)p.Distance),first?.Latitude,first?.Longitude,last?.Latitude,last?.Longitude);
    }
    public static TripReportRow[] Events(ReportVehicle vehicle,IReadOnlyList<PositionPoint> points,DateTime from)
    {
        if (points.Any(p => p.Speed == null))
            return KnownSegments(points).SelectMany(part => Events(vehicle, part,
                part[0].Time == points[0].Time ? from : part[0].Time)).ToArray();
        var rows=new List<TripReportRow>();var previous=from;
        foreach(var trip in Trips(points)){
            var first=trip[0];var last=trip[^1];
            rows.Add(new(vehicle,"stop",previous,first.Time,(long)(first.Time-previous).TotalSeconds,0,first.Latitude??decimal.MinValue,first.Longitude??decimal.MinValue,false,false,AverageSpeed:0));
            var speed=0;foreach(var p in trip)speed=unchecked(speed+p.Speed!.Value);
            rows.Add(new(vehicle,"trip",first.Time,last.Time,(long)(last.Time-first.Time).TotalSeconds,trip.Sum(p=>(long)p.Distance),first.Latitude??decimal.MinValue,first.Longitude??decimal.MinValue,false,false,AverageSpeed:speed/trip.Length));
            previous=last.Time;
        }
        return rows.ToArray();
    }
}
