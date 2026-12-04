using System.Text.Json;
using TrackNet.Api.Users;
namespace TrackNet.Api.SavedRoutes;

public static class RouteComposition
{
    private static ManagementException Invalid()=>new(400,"Некоректні частини маршруту або джерела GPS.");
    public static void Validate(JsonElement root)
    {
        var sources=root.GetProperty("sources");var items=root.GetProperty("items");
        if(sources.ValueKind!=JsonValueKind.Array||sources.GetArrayLength()>50||items.ValueKind!=JsonValueKind.Array||items.GetArrayLength()>500)throw Invalid();
        long count=0;
        foreach(var source in sources.EnumerateArray()){
            if(source.GetProperty("kind").GetString()!="gps-track")throw Invalid();
            RouteWaypoints.Validate(source.GetRawText());
            count+=source.GetProperty("tracks").EnumerateArray().Sum(p=>(long)p.GetArrayLength());
            if(count>100000)throw new ManagementException(422,"У маршруті підтримується до 100 000 вихідних GPS-точок.");
        }
        var itemIndex=0;long geometryCount=0;
        foreach(var item in items.EnumerateArray()){
            if(item.TryGetProperty("trackIndex",out var index)){
                if(!index.TryGetInt32(out var i)||i<0||i>=sources.GetArrayLength()||item.GetProperty("latLng").ValueKind!=JsonValueKind.Null)throw Invalid();
                if(item.TryGetProperty("name",out var name)&&(name.ValueKind!=JsonValueKind.String||name.GetString()!.Length>1000))throw Invalid();
            }else RouteWaypoints.Validate("["+item.GetRawText()+"]");
            if(item.TryGetProperty("manualToNext",out var manual)) {
                if(manual.ValueKind is not (JsonValueKind.True or JsonValueKind.False))throw Invalid();
                if(manual.GetBoolean()&&(itemIndex+1>=items.GetArrayLength()||item.TryGetProperty("gpsToNext",out _)||item.TryGetProperty("roadToNext",out _)||item.TryGetProperty("breakAfter",out var manualGap)&&manualGap.GetBoolean()))throw Invalid();
            }
            var hasGps=item.TryGetProperty("gpsToNext",out var gps);
            var hasRoad=item.TryGetProperty("roadToNext",out var road);
            var broken=item.TryGetProperty("breakAfter",out var gap)&&gap.GetBoolean();
            if(hasGps&&hasRoad||(hasGps||hasRoad)&&(broken||itemIndex+1>=items.GetArrayLength()||item.GetProperty("latLng").ValueKind==JsonValueKind.Null||items[itemIndex+1].GetProperty("latLng").ValueKind==JsonValueKind.Null))throw Invalid();
            if(hasGps){
                var source=gps.GetProperty("sourceIndex").GetInt32();var segment=gps.GetProperty("segmentIndex").GetInt32();
                var from=gps.GetProperty("fromIndex").GetInt32();var to=gps.GetProperty("toIndex").GetInt32();
                if(source<0||source>=sources.GetArrayLength()||segment<0||segment>=sources[source].GetProperty("tracks").GetArrayLength())throw Invalid();
                var line=sources[source].GetProperty("tracks")[segment];
                if(from<0||to<=from||to>=line.GetArrayLength())throw Invalid();
                static bool Same(JsonElement location,JsonElement point)=>location.GetProperty("lat").GetDouble()==point.GetProperty("latitude").GetDouble()&&location.GetProperty("lng").GetDouble()==point.GetProperty("longitude").GetDouble();
                if(!Same(item.GetProperty("latLng"),line[from])||!Same(items[itemIndex+1].GetProperty("latLng"),line[to]))throw Invalid();
            }
            if(hasRoad){
                var line=road.GetProperty("coordinates");if(line.ValueKind!=JsonValueKind.Array||line.GetArrayLength()<2)throw Invalid();
                foreach(var point in line.EnumerateArray()){
                    if(++geometryCount>200000||point.GetArrayLength()!=2)throw Invalid();
                    var lng=point[0].GetDouble();var lat=point[1].GetDouble();
                    if(!double.IsFinite(lng)||!double.IsFinite(lat)||Math.Abs(lng)>180||Math.Abs(lat)>90)throw Invalid();
                }
                foreach(var field in new[]{"distance","duration"}){var value=road.GetProperty(field).GetDouble();if(!double.IsFinite(value)||value<0)throw Invalid();}
                if(road.GetProperty("steps").ValueKind!=JsonValueKind.Array||road.GetProperty("steps").GetArrayLength()!=0)throw Invalid();
            }
            itemIndex++;
        }
    }
    public static JsonElement[] Sources(string data)
    {
        if(!data.TrimStart().StartsWith('{'))return [];
        using var document=JsonDocument.Parse(data);var root=document.RootElement;
        return root.GetProperty("kind").GetString() switch {
            "gps-track"=>[root.Clone()],
            "composed-route"=>root.GetProperty("sources").EnumerateArray().Select(s=>s.Clone()).ToArray(),
            _=>throw Invalid()
        };
    }
    public static int[] Vehicles(string data)
    {
        try{return Sources(data).Select(s=>s.GetProperty("source").GetProperty("vehicleId").GetInt32()).Distinct().ToArray();}
        catch{return [-1];}
    }
    public static void PreserveOriginals(string before,string after)
    {
        var current=Sources(after);
        foreach(var original in Sources(before))
            if(current.Any(s=>JsonElement.DeepEquals(original.GetProperty("source"),s.GetProperty("source"))&&!JsonElement.DeepEquals(original.GetProperty("tracks"),s.GetProperty("tracks"))))
                throw new ManagementException(400,"Вихідні GPS-точки збереженого треку не можна змінювати.");
    }
}
