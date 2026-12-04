using System.Globalization;
using System.Text.Json;
using TrackNet.Api.Users;

namespace TrackNet.Api.SavedRoutes;

public sealed record MatchRequest(JsonElement Track, double ToleranceMeters = 5);
public sealed record MatchedSegment(double[][] Coordinates, double Confidence);
public sealed record MatchResult(MatchedSegment[] Segments, int InputPointCount, int MatchedPointCount, int UnmatchedPointCount, int GeometryPointCount, int SimplifiedPointCount, double ToleranceMeters);

public sealed class TrackMatching(HttpClient http, IConfiguration configuration)
{
    private static ManagementException Invalid() => new(502,"OSRM повернув некоректний результат зіставлення.");
    public async Task<MatchResult> Match(MatchRequest input,CancellationToken ct)
    {
        if(input.Track.ValueKind!=JsonValueKind.Object)throw new ManagementException(400,"Оберіть GPS-трек.");
        RouteWaypoints.Validate(input.Track.GetRawText());
        if(input.Track.ValueKind!=JsonValueKind.Object || input.Track.GetProperty("kind").GetString()!="gps-track" || !double.IsFinite(input.ToleranceMeters) || input.ToleranceMeters is < 0 or > 100)
            throw new ManagementException(400,"Оберіть GPS-трек і точність проріджування від 0 до 100 метрів.");
        if(!Uri.TryCreate(configuration["Routing:BaseUrl"],UriKind.Absolute,out var endpoint)||endpoint.Scheme is not ("http" or "https")||!string.IsNullOrEmpty(endpoint.UserInfo)||!string.IsNullOrEmpty(endpoint.Query)||!string.IsNullOrEmpty(endpoint.Fragment))
            throw new ManagementException(503,"Сервіс OSRM не налаштований.");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(TimeSpan.FromMinutes(2));
        var token=deadline.Token;var segments=new List<MatchedSegment>();int total=0,matched=0,geometryCount=0;
        try
        {
            foreach(var track in input.Track.GetProperty("tracks").EnumerateArray())
            {
                var points=track.EnumerateArray().ToArray();total+=points.Length;
                var found=new bool[points.Length];
                // Overlapping batches retain coverage, but are never joined across OSRM gaps.
                for(var offset=0;offset<points.Length-1;offset+=99)
                {
                    token.ThrowIfCancellationRequested();
                    var batch=points.Skip(offset).Take(100).ToArray();
                    var coordinates=string.Join(';',batch.Select(p=>p.GetProperty("longitude").GetDouble().ToString("G",CultureInfo.InvariantCulture)+","+p.GetProperty("latitude").GetDouble().ToString("G",CultureInfo.InvariantCulture)));
                    var timestamps=string.Join(';',batch.Select(p=>new DateTimeOffset(DateTime.SpecifyKind(p.GetProperty("time").GetDateTime(),DateTimeKind.Utc)).ToUnixTimeSeconds()));
                    var url=endpoint.AbsoluteUri.TrimEnd('/')+"/match/v1/driving/"+coordinates+"?overview=full&geometries=geojson&steps=false&gaps=split&tidy=false&generate_hints=false&timestamps="+timestamps+"&radiuses="+string.Join(';',batch.Select(_=>"25"));
                    using var response=await http.GetAsync(url,token);
                    using var document=JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
                    var root=document.RootElement;var code=root.GetProperty("code").GetString();
                    if(code is "NoMatch" or "NoSegment")continue;
                    if(code=="TooBig")throw new ManagementException(422,"OSRM не підтримує розмір пакета GPS-точок.");
                    if(!response.IsSuccessStatusCode||code!="Ok")throw Invalid();
                    var tracepoints=root.GetProperty("tracepoints").EnumerateArray().ToArray();
                    if(tracepoints.Length!=batch.Length)throw Invalid();
                    var matchings=root.GetProperty("matchings").EnumerateArray().ToArray();
                    for(var i=0;i<tracepoints.Length;i++)if(tracepoints[i].ValueKind!=JsonValueKind.Null){
                        var index=tracepoints[i].GetProperty("matchings_index").GetInt32();if(index<0||index>=matchings.Length)throw Invalid();found[offset+i]=true;
                    }
                    for(var m=0;m<matchings.Length;m++)
                    {
                        var match=matchings[m];var confidence=match.GetProperty("confidence").GetDouble();
                        if(!double.IsFinite(confidence)||confidence is < 0 or > 1)throw Invalid();
                        var geometry=match.GetProperty("geometry");if(geometry.GetProperty("type").GetString()!="LineString")throw Invalid();
                        var line=geometry.GetProperty("coordinates").EnumerateArray().Select(p=>{
                            if(p.GetArrayLength()!=2)throw Invalid();var lng=p[0].GetDouble();var lat=p[1].GetDouble();
                            if(!double.IsFinite(lng)||!double.IsFinite(lat)||Math.Abs(lng)>180||Math.Abs(lat)>90)throw Invalid();return new[]{lng,lat};
                        }).ToArray();
                        geometryCount+=line.Length;if(line.Length<2||geometryCount>200000)throw new ManagementException(422,"Результат надто великий. Скоротіть період.");
                        var anchors=new SortedSet<int>{0,line.Length-1};
                        // Keep the snapped vertices nearest stationary observations when thinning.
                        for(var i=0;i<batch.Length;i++)if(tracepoints[i].ValueKind!=JsonValueKind.Null&&tracepoints[i].GetProperty("matchings_index").GetInt32()==m&&batch[i].GetProperty("speed").ValueKind==JsonValueKind.Number&&batch[i].GetProperty("speed").GetDouble()<=4){
                            var location=tracepoints[i].GetProperty("location");var point=new[]{location[0].GetDouble(),location[1].GetDouble()};
                            var nearest=Enumerable.Range(0,line.Length).MinBy(j=>DistanceSquared(point,line[j],line[j]));anchors.Add(nearest);
                        }
                        var simplified=new List<double[]>();var stops=anchors.ToArray();
                        for(var i=1;i<stops.Length;i++){var part=Simplify(line[stops[i-1]..(stops[i]+1)],input.ToleranceMeters,token);simplified.AddRange(i==1?part:part.Skip(1));}
                        segments.Add(new(simplified.ToArray(),confidence));
                    }
                }
                matched+=found.Count(v=>v);
            }
            if(segments.Count==0)throw new ManagementException(422,"OSRM не зміг зіставити трек із дорогами. Оригінал збережено.");
            return new(segments.ToArray(),total,matched,total-matched,geometryCount,segments.Sum(s=>s.Coordinates.Length),input.ToleranceMeters);
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw new ManagementException(504,"Зіставлення не завершено вчасно. Скоротіть період; оригінал не змінено.");}
        catch(HttpRequestException){throw new ManagementException(502,"OSRM тимчасово недоступний. Оригінал не змінено.");}
        catch(Exception ex) when(ex is JsonException or InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException or FormatException or OverflowException){throw Invalid();}
    }
    public static double[][] Simplify(double[][] points,double tolerance,CancellationToken ct=default)
    {
        if(points.Length<=2||tolerance==0)return points;
        var keep=new bool[points.Length];keep[0]=keep[^1]=true;var pending=new Stack<(int First,int Last)>();pending.Push((0,points.Length-1));
        while(pending.TryPop(out var part)){
            ct.ThrowIfCancellationRequested();var greatest=tolerance*tolerance;var index=-1;
            for(var i=part.First+1;i<part.Last;i++){var distance=DistanceSquared(points[i],points[part.First],points[part.Last]);if(distance>greatest){greatest=distance;index=i;}}
            if(index>=0){keep[index]=true;pending.Push((part.First,index));pending.Push((index,part.Last));}
        }
        return points.Where((_,i)=>keep[i]).ToArray();
    }
    private static double DistanceSquared(double[] point,double[] a,double[] b)
    {
        static double Wrap(double degrees)=>((degrees+540)%360)-180;
        var scale=Math.Cos(point[1]*Math.PI/180)*111195;
        var x=Wrap(point[0]-a[0])*scale;var y=(point[1]-a[1])*111195;
        var dx=Wrap(b[0]-a[0])*scale;var dy=(b[1]-a[1])*111195;
        var t=dx*dx+dy*dy==0?0:Math.Clamp((x*dx+y*dy)/(dx*dx+dy*dy),0,1);
        return Math.Pow(x-t*dx,2)+Math.Pow(y-t*dy,2);
    }
}
