using System.Text.Json;
using System.Text.Json.Serialization;
using TrackNet.Api.Users;

namespace TrackNet.Api.SavedRoutes;

public sealed record GpsOptimizationRequest(JsonElement Track);
public sealed record GpsEdge(int SourceIndex,int SegmentIndex,int FromIndex,int ToIndex);
public sealed record EditableGpsPoint(RoadPoint LatLng,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] GpsEdge? GpsToNext=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] RoadResult? RoadToNext=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] bool BreakAfter=false);
public sealed record EditableGpsRoute(EditableGpsPoint[] Points,int OriginalPoints,int RawSections);

public sealed class GpsRouteOptimization(OsrmClient osrm)
{
    public async Task<EditableGpsRoute> Optimize(JsonElement track,CancellationToken ct)
    {
        var result=new List<EditableGpsPoint>();int calls=0,raw=0,original=0,segment=0;
        foreach(var part in track.GetProperty("tracks").EnumerateArray()){
            var points=part.EnumerateArray().Select(p=>new RoadPoint(p.GetProperty("latitude").GetDouble(),p.GetProperty("longitude").GetDouble())).ToArray();
            original+=points.Length;
            async Task Visit(int start,int end){
                ct.ThrowIfCancellationRequested();
                if(result.Count>=499)throw new ManagementException(422,"Потрібно більше 500 опорних точок. Скоротіть GPS-ділянку; оригінал не змінено.");
                RoadResult? road=null;
                if(calls<256){
                    calls++;
                    try{road=await osrm.Calculate(new([points[start],points[end]]),ct);}
                    catch(ManagementException ex)when(ex.Status==422){ /* Missing road: retain GPS geometry. */ }
                }
                if(road!=null&&FollowsTrack(points[start..(end+1)].Select(p=>new[]{p.Lng!.Value,p.Lat!.Value}).ToArray(),road.Coordinates)){
                    result.Add(new(points[start],RoadToNext:road with{Steps=[],Legs=null}));return;
                }
                if(end-start>1&&calls<256){var middle=(start+end)/2;await Visit(start,middle);await Visit(middle,end);}
                else {result.Add(new(points[start],GpsToNext:new(0,segment,start,end)));raw++;}
            }
            if(points.Length>1)await Visit(0,points.Length-1);
            result.Add(new(points[^1],BreakAfter:true));segment++;
            if(result.Count>500)throw new ManagementException(422,"Потрібно більше 500 опорних точок. Скоротіть GPS-ділянку.");
        }
        if(result.Count>0)result[^1]=result[^1] with{BreakAfter=false};
        return new(result.ToArray(),original,raw);
    }
    // Ordered, bidirectional comparison. Sampling both paths prevents a shortcut across
    // a bend from passing merely because its endpoints lie on the recorded track.
    public static bool FollowsTrack(double[][] gps,double[][] road)
    {
        const double tolerance=20;
        static double Length(double[][] line)=>line.Zip(line.Skip(1)).Sum(p=>Distance(p.First,p.Second));
        if(gps.Length<2||road.Length<2)return false;
        var length=Length(gps);
        if(Math.Abs(length-Length(road))>Math.Max(20,length*.05))return false;
        var a=Sample(gps);var b=Sample(road);if(a==null||b==null)return false;
        var previous=new bool[b.Length];
        for(var i=0;i<a.Length;i++){
            var current=new bool[b.Length];
            for(var j=0;j<b.Length;j++)current[j]=Distance(a[i],b[j])<=tolerance&&
                (i==0&&j==0||i>0&&previous[j]||j>0&&current[j-1]||i>0&&j>0&&previous[j-1]);
            previous=current;
        }
        return previous[^1];
    }
    private static double[][]? Sample(double[][] line){
        var result=new List<double[]>{line[0]};
        for(var i=1;i<line.Length;i++){
            var distance=Distance(line[i-1],line[i]);if(distance<.01)continue;
            var count=(int)Math.Ceiling(distance/10);if(count>512||result.Count+count>512)return null;
            for(var n=1;n<=count;n++){var t=(double)n/count;result.Add([line[i-1][0]+(line[i][0]-line[i-1][0])*t,line[i-1][1]+(line[i][1]-line[i-1][1])*t]);}
        }return result.ToArray();
    }
    private static double Distance(double[] a,double[] b){var x=(a[0]-b[0])*111320*Math.Cos((a[1]+b[1])*Math.PI/360);var y=(a[1]-b[1])*111320;return Math.Sqrt(x*x+y*y);}
}
