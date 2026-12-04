using System.Text.Json;
using System.Net;
using Microsoft.Extensions.Configuration;
using TrackNet.Api.SavedRoutes;
using TrackNet.Api.Users;
using Xunit;
namespace TrackNet.Api.Tests;
public class RouteCompositionTests
{
    private static object Source(int vehicle=1)=>new {kind="gps-track",tracks=new[]{new[]{new {time="2026-11-28T10:00:00",latitude=50.0,longitude=30.0,speed=10},new {time="2026-11-28T10:01:00",latitude=50.01,longitude=30.01,speed=20}}},source=new {vehicleId=vehicle,vehicleName="Авто",from="2026-11-28",to="2026-11-28",fromTime="00:00",toTime="23:59"}};
    private static string Composition(object[] sources,object[] items)=>JsonSerializer.Serialize(new{kind="composed-route",sources,items});
    [Fact] public void MixedRouteKeepsEverySourceAndValidatesReferences()
    {
        var data=Composition([Source(1),Source(2)],[new{latLng=new{lat=50,lng=30}},new{latLng=(object?)null,trackIndex=1},new{latLng=new{lat=51,lng=31}}]);
        RouteWaypoints.Validate(data);Assert.Equal(new[]{1,2},RouteComposition.Vehicles(data));
        Assert.Throws<ManagementException>(()=>RouteWaypoints.Validate(Composition([Source()],[new{latLng=(object?)null,trackIndex=2}])));
        Assert.Throws<ManagementException>(()=>RouteWaypoints.Validate(Composition([Source()],[new{latLng=new{lat=50,lng=30},trackIndex=0}])));
        Assert.Throws<ManagementException>(()=>RouteWaypoints.Validate("[{\"latLng\":null,\"trackIndex\":0}]"));
    }
    [Fact] public void ConvertedTrackCanDropArchiveButRetainedOriginalCannotChange()
    {
        var legacy=JsonSerializer.Serialize(Source());
        var mixed=Composition([Source(),Source(2)],[new{latLng=(object?)null,trackIndex=0}]);
        RouteComposition.PreserveOriginals(legacy,mixed);
        RouteComposition.PreserveOriginals(mixed,Composition([Source(),Source(2)],[]));
        RouteComposition.PreserveOriginals(legacy,Composition([Source(2)],[]));
        RouteComposition.PreserveOriginals(legacy,Composition([], [new{latLng=new{lat=50,lng=30}}]));
        Assert.Throws<ManagementException>(()=>RouteComposition.PreserveOriginals(legacy,mixed.Replace("50.01","50.02")));
    }
    [Fact] public void OptimizationRequiresTheSameOrderedPathAndLength()
    {
        RoadResult R(double[][] p,double distance=100)=>new(p,distance,0,[]);
        var baseline=R([[30,50],[30.001,50],[30.002,50]]);
        Assert.True(RouteOptimization.SamePath(baseline,R([[30,50],[30.002,50]])));
        Assert.False(RouteOptimization.SamePath(baseline,R([[30.002,50],[30,50]])));
        Assert.False(RouteOptimization.SamePath(baseline,R([[30,50],[30.001,50.001],[30.002,50]])));
        Assert.False(RouteOptimization.SamePath(baseline,R([[30,50],[30.002,50]],102)));
        Assert.False(RouteOptimization.SamePath(baseline,R([[30,50],[30.002,50],[30.001,50],[30.002,50]])));
    }
    [Fact] public void ManualEdgesSaveWithoutGpsArchiveAndRejectConflictingModes()
    {
        object P(bool manual)=>new{latLng=new{lat=50,lng=30},manualToNext=manual};
        RouteWaypoints.Validate(Composition([], [P(true),P(false)]));
        Assert.Throws<ManagementException>(()=>RouteWaypoints.Validate(Composition([], [P(true)])));
        Assert.Throws<ManagementException>(()=>RouteWaypoints.Validate(Composition([], [new{latLng=new{lat=50,lng=30},manualToNext=true,breakAfter=true},P(false)])));
        Assert.Throws<ManagementException>(()=>RouteWaypoints.Validate(Composition([], [new{latLng=new{lat=50,lng=30},manualToNext="yes"},P(false)])));
    }
    private sealed class Handler:HttpMessageHandler{
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){Calls++;return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("""{"code":"Ok","routes":[{"distance":100,"duration":20,"geometry":{"type":"LineString","coordinates":[[30,50],[30.002,50]]},"legs":[]}]}""")});}
    }
    [Fact] public async Task RedundantViaPointsAreRemovedButEndpointsRemain()
    {
        var handler=new Handler();using var http=new HttpClient(handler);
        var osrm=new OsrmClient(http,new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{{"Routing:BaseUrl","http://osrm.test"}}).Build());
        var result=await new RouteOptimization(osrm).Optimize(new([new(50,30),new(50,30.001),new(50,30.002)]),default);
        Assert.Equal(new[]{0,2},result.KeptIndices);Assert.Equal(1,result.Removed);Assert.Equal(2,handler.Calls);
        Assert.Throws<ManagementException>(()=>RouteWaypoints.Validate(Composition([new{kind="composed-route"}],[])));
    }
}
