using System.Text.Json;
using TrackNet.Api.Users;
namespace TrackNet.Api.Monitoring;

public sealed class LegacyReportZones
{
    private readonly (HistoryZone Zone,(double Lat,double Lon)[][] Polygons)[] zones;
    public LegacyReportZones(IEnumerable<HistoryZone> zones)
    {
        this.zones=zones.Select(z=>{
            try{
                using var doc=JsonDocument.Parse(z.Shapes);
                var polygons=doc.RootElement.GetProperty("features").EnumerateArray()
                    .Select(f=>f.GetProperty("geometry")).Where(g=>g.GetProperty("type").GetString()=="Polygon")
                    .Select(g=>g.GetProperty("coordinates").EnumerateArray().SelectMany(r=>r.EnumerateArray())
                        .Select(p=>(Lat:p[1].GetDouble(),Lon:p[0].GetDouble())).ToArray()).ToArray();
                return(z,polygons);
            }catch(Exception ex)when(ex is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException){throw new ManagementException(422,$"Некоректна геозона: {z.Name}");}
        }).ToArray();
    }
    public bool Contains(int id,decimal? latitude,decimal? longitude)=>zones.Where(z=>z.Zone.Id==id).Any(z=>Hit(z.Polygons,latitude,longitude));
    public string? Name(decimal? latitude,decimal? longitude)=>zones.FirstOrDefault(z=>Hit(z.Polygons,latitude,longitude)).Zone?.Name;
    private static bool Hit((double Lat,double Lon)[][] polygons,decimal? latitude,decimal? longitude){
        if(latitude==null||longitude==null)return false;
        // Java Position exposes Float, while GeoJSON vertex coordinates are doubles.
        var lat=(double)(float)latitude.Value;var lon=(double)(float)longitude.Value;
        foreach(var ring in polygons){var inside=false;
            for(int i=0,j=ring.Length-1;i<ring.Length;j=i++){
                var a=ring[i];var b=ring[j];
                if(((a.Lon<=lon&&lon<b.Lon)||(b.Lon<=lon&&lon<a.Lon))&&lat>(b.Lat-a.Lat)*(lon-a.Lon)/(b.Lon-a.Lon)+a.Lat)inside=!inside;
            }
            if(inside)return true;
        }return false;
    }
}
