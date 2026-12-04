using TrackNet.Api.Users;
namespace TrackNet.Api.SavedRoutes;
public sealed record OptimizationResult(int[] KeptIndices,int Removed);
public sealed class RouteOptimization(OsrmClient osrm)
{
    public async Task<OptimizationResult> Optimize(RoadRequest input,CancellationToken ct)
    {
        var baseline=await osrm.Calculate(input,ct);var points=input.Points!;
        var kept=Enumerable.Range(0,points.Length).ToList();
        // Compare against the initial path every time, so small deviations cannot accumulate.
        for(var index=1;index<kept.Count-1;){
            ct.ThrowIfCancellationRequested();var candidate=kept.Where((_,i)=>i!=index).ToArray();
            var route=await osrm.Calculate(new(candidate.Select(i=>points[i]).ToArray()),ct);
            if(SamePath(baseline,route))kept.RemoveAt(index);else index++;
        }
        return new(kept.ToArray(),points.Length-kept.Count);
    }
    public static bool SamePath(RoadResult first,RoadResult second)
    {
        // Deliberately conservative: same ordered geometry, after removing only duplicate
        // and collinear vertices introduced by an OSRM waypoint. No shortest-path shortcut.
        if(Math.Abs(first.Distance-second.Distance)>1)return false;
        var a=Normalize(first.Coordinates);var b=Normalize(second.Coordinates);
        if(a.Length!=b.Length)return false;
        return a.Zip(b).All(p=>DistanceSquared(p.First,p.Second)<=0.25);
    }
    private static double[][] Normalize(double[][] points)
    {
        var result=new List<double[]>();
        foreach(var point in points){
            if(result.Count>0&&DistanceSquared(result[^1],point)<0.0001)continue;
            while(result.Count>1&&OnSegment(result[^2],result[^1],point))result.RemoveAt(result.Count-1);
            result.Add(point);
        }return result.ToArray();
    }
    private static double DistanceSquared(double[] a,double[] b){var x=(a[0]-b[0])*111320*Math.Cos((a[1]+b[1])*Math.PI/360);var y=(a[1]-b[1])*111320;return x*x+y*y;}
    private static bool OnSegment(double[] a,double[] b,double[] c){
        var x=(c[0]-a[0])*Math.Cos(a[1]*Math.PI/180);var y=c[1]-a[1];var length=x*x+y*y;if(length==0)return false;
        var bx=(b[0]-a[0])*Math.Cos(a[1]*Math.PI/180);var by=b[1]-a[1];var t=(bx*x+by*y)/length;
        return t>=0&&t<=1&&Math.Pow((bx-t*x)*111320,2)+Math.Pow((by-t*y)*111320,2)<=0.01;
    }
}
