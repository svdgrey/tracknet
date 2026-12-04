using System.Text.Json;
using TrackNet.Api.Users;

namespace TrackNet.Api.SavedRoutes;

public static class RouteWaypoints
{
    public const string Empty = "[]";
    private static ManagementException Invalid() => new(400, "Перевірте точки маршруту: широта від -90 до 90, довгота від -180 до 180; не більше 500 точок.");
    public static void Validate(string? data)
    {
        if (data == null || data.Length > 20000000) throw Invalid();
        if (data == "") return; // Legacy routes were created with an empty string.
        try
        {
            using var document = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 16 });
            var points = document.RootElement;
            if(points.ValueKind == JsonValueKind.Object){if(points.GetProperty("kind").GetString()=="composed-route")RouteComposition.Validate(points);else ValidateTrack(points);return;}
            if(data.Length > 250000)throw Invalid();
            if (points.ValueKind != JsonValueKind.Array || points.GetArrayLength() > 500) throw Invalid();
            foreach (var point in points.EnumerateArray())
            {
                if (point.ValueKind != JsonValueKind.Object) throw Invalid();
                if(point.TryGetProperty("trackIndex",out _))throw Invalid();
                var location = point.GetProperty("latLng");
                if (location.ValueKind != JsonValueKind.Null)
                {
                    var lat = location.GetProperty("lat").GetDouble();
                    var lng = location.GetProperty("lng").GetDouble();
                    if (!double.IsFinite(lat) || !double.IsFinite(lng) || lat is < -90 or > 90 || lng is < -180 or > 180) throw Invalid();
                }
                if (point.TryGetProperty("name", out var name) && (name.ValueKind != JsonValueKind.String || name.GetString()!.Length > 1000)) throw Invalid();
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
        { throw Invalid(); }
    }
    private static void ValidateTrack(JsonElement root)
    {
        if(root.GetProperty("kind").GetString()!="gps-track")throw Invalid();
        var tracks=root.GetProperty("tracks");
        if(tracks.ValueKind!=JsonValueKind.Array)throw Invalid();
        var count=0;
        foreach(var part in tracks.EnumerateArray())
        {
            if(part.ValueKind!=JsonValueKind.Array||part.GetArrayLength()==0)throw Invalid();
            DateTime? previous=null;
            foreach(var point in part.EnumerateArray())
            {
                if(++count>100000)throw Invalid();
                var lat=point.GetProperty("latitude").GetDouble();var lng=point.GetProperty("longitude").GetDouble();
                if(!double.IsFinite(lat)||!double.IsFinite(lng)||lat is < -90 or >90||lng is < -180 or >180)throw Invalid();
                var time=point.GetProperty("time").GetDateTime();if(previous.HasValue&&time<=previous.Value)throw Invalid();previous=time;
                var speed=point.GetProperty("speed");if(speed.ValueKind!=JsonValueKind.Null&&(!speed.TryGetInt32(out var value)||value<0))throw Invalid();
            }
        }
        if(count==0)throw Invalid();
        if(root.TryGetProperty("processed",out var processed))
        {
            var segments=processed.GetProperty("segments");if(segments.ValueKind!=JsonValueKind.Array||segments.GetArrayLength() is <1 or >100000)throw Invalid();
            var vertices=0;
            foreach(var segment in segments.EnumerateArray()){
                var confidence=segment.GetProperty("confidence").GetDouble();if(!double.IsFinite(confidence)||confidence is <0 or >1)throw Invalid();
                var line=segment.GetProperty("coordinates");if(line.ValueKind!=JsonValueKind.Array||line.GetArrayLength()<2)throw Invalid();
                foreach(var p in line.EnumerateArray()){if(++vertices>200000||p.GetArrayLength()!=2)throw Invalid();var lng=p[0].GetDouble();var lat=p[1].GetDouble();if(!double.IsFinite(lat)||!double.IsFinite(lng)||Math.Abs(lat)>90||Math.Abs(lng)>180)throw Invalid();}
            }
            var tolerance=processed.GetProperty("toleranceMeters").GetDouble();if(!double.IsFinite(tolerance)||tolerance is <0 or >100)throw Invalid();
            var input=processed.GetProperty("inputPointCount").GetInt32();var matched=processed.GetProperty("matchedPointCount").GetInt32();var unmatched=processed.GetProperty("unmatchedPointCount").GetInt32();
            if(input!=count||matched<0||unmatched<0||(long)matched+unmatched!=count||processed.GetProperty("simplifiedPointCount").GetInt32()!=vertices||processed.GetProperty("geometryPointCount").GetInt32()<vertices)throw Invalid();
        }
        var source=root.GetProperty("source");
        if(source.GetProperty("vehicleId").GetInt32()<=0||source.GetProperty("vehicleName").GetString() is not {Length:<=1000})throw Invalid();
        TrackNet.Api.Monitoring.HistoryReader.TimedRange(source.GetProperty("from").GetString()!,source.GetProperty("to").GetString()!,source.GetProperty("fromTime").GetString(),source.GetProperty("toTime").GetString());
    }

}
