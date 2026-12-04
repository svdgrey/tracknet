using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using TrackNet.Api.SavedRoutes;
using TrackNet.Api.Users;
using Xunit;

namespace TrackNet.Api.Tests;

public class GpsRouteOptimizationTests
{
    [Fact] public void ComparisonChecksBendsDirectionAndBacktracking(){
        double[][] straight=[[30,50],[30.001,50],[30.002,50]];
        Assert.True(GpsRouteOptimization.FollowsTrack(straight,[[30,50],[30.002,50]]));
        Assert.False(GpsRouteOptimization.FollowsTrack(straight,[[30.002,50],[30,50]]));
        Assert.False(GpsRouteOptimization.FollowsTrack([[30,50],[30.001,50.002],[30.002,50]],straight));
        Assert.False(GpsRouteOptimization.FollowsTrack([[30,50],[30.002,50],[30,50],[30.002,50]],straight));
        Assert.False(GpsRouteOptimization.FollowsTrack(straight,[[30,50],[30.001,50.002],[30.002,50]]));
    }
    private sealed class Handler(bool missing=false,bool unavailable=false):HttpMessageHandler{
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
            if(unavailable)throw new HttpRequestException();
            var coordinates=request.RequestUri!.AbsolutePath.Split('/').Last().Split(';').Select(p=>p.Split(',').Select(v=>double.Parse(v,System.Globalization.CultureInfo.InvariantCulture)).ToArray()).ToArray();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(missing?"{\"code\":\"NoRoute\"}":JsonSerializer.Serialize(new{code="Ok",routes=new[]{new{distance=100,duration=10,geometry=new{type="LineString",coordinates},legs=Array.Empty<object>()}}}))});
        }
    }
    private static JsonElement Track()=>JsonSerializer.SerializeToElement(new{kind="gps-track",tracks=new[]{new[]{
        new{time="2026-01-01T10:00:00",latitude=50d,longitude=30d,speed=10},
        new{time="2026-01-01T10:01:00",latitude=50d,longitude=30.001,speed=10},
        new{time="2026-01-01T10:02:00",latitude=50d,longitude=30.002,speed=10}},new[]{new{time="2026-01-01T12:00:00",latitude=51d,longitude=31d,speed=0}}},source=new{vehicleId=1,vehicleName="Test",from="2026-01-01",to="2026-01-01",fromTime="00:00",toTime="23:59"},invalidPointCount=0,gapCount=1});
    [Theory][InlineData(false)][InlineData(true)]
    public async Task ConversionPreservesGapsAndKeepsRawEdgesWhenRoadMissing(bool missing){
        using var http=new HttpClient(new Handler(missing));var client=new OsrmClient(http,new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{{"Routing:BaseUrl","http://osrm.test"}}).Build());
        var track=Track();var result=await new GpsRouteOptimization(client).Optimize(track,default);
        Assert.Equal(missing?4:3,result.Points.Length);Assert.Equal(missing?2:0,result.RawSections);
        Assert.True(result.Points[^2].BreakAfter);Assert.False(result.Points[^1].BreakAfter);
        if(missing)Assert.NotNull(result.Points[0].GpsToNext);else Assert.NotNull(result.Points[0].RoadToNext);
        var data=JsonSerializer.Serialize(new{kind="composed-route",sources=new[]{track},items=result.Points},new JsonSerializerOptions(JsonSerializerDefaults.Web));
        RouteWaypoints.Validate(data);RouteComposition.PreserveOriginals(track.GetRawText(),data);
    }
    [Fact] public async Task UpstreamFailureDoesNotReturnPartialConversion(){
        using var http=new HttpClient(new Handler(unavailable:true));var client=new OsrmClient(http,new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{{"Routing:BaseUrl","http://osrm.test"}}).Build());
        var ex=await Assert.ThrowsAsync<ManagementException>(()=>new GpsRouteOptimization(client).Optimize(Track(),default));Assert.Equal(502,ex.Status);
    }
}
