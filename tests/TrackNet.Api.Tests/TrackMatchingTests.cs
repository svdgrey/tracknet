using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using TrackNet.Api.SavedRoutes;
using TrackNet.Api.Users;
using Xunit;

namespace TrackNet.Api.Tests;
public sealed class TrackMatchingTests
{
    private sealed class Handler(Func<HttpRequestMessage,HttpResponseMessage> send):HttpMessageHandler{
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>Task.FromResult(send(request));
    }
    private static MatchRequest Input(int count=3)=>new(JsonSerializer.SerializeToElement(new{kind="gps-track",tracks=new[]{Enumerable.Range(0,count).Select(i=>new{time=new DateTime(2020,3,28,8,0,0).AddSeconds(i),latitude=50.0,longitude=30+i*0.0001,speed=20}).ToArray()},source=new{vehicleId=1,vehicleName="Vehicle",from="2020-03-28",to="2020-03-28",fromTime="00:00",toTime="23:59"}}),5);
    private static TrackMatching Client(Func<HttpRequestMessage,HttpResponseMessage> send)=>new(new HttpClient(new Handler(send)),new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{{"Routing:BaseUrl","http://osrm.test"}}).Build());
    private static HttpResponseMessage Reply(int count,bool unmatched=false)
    {
        var body=new {
            code="Ok",
            tracepoints=Enumerable.Range(0,count).Select(i=>unmatched&&i==1?null:new{matchings_index=0,location=new[]{30+i*0.0001,50.0}}).ToArray(),
            matchings=new[]{new{confidence=0.9,geometry=new{type="LineString",coordinates=new[]{new[]{30.0,50.0},new[]{30.0001,50.0},new[]{30.0002,50.0}}}}}
        };
        return new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(body))};
    }
    [Fact]
    public async Task MatchingThinsGeometryCountsUnmatchedAndKeepsOriginal()
    {
        var input=Input();var original=input.Track.GetRawText();
        var client=Client(request=>{Assert.Contains("/match/v1/driving/30,50;",request.RequestUri!.OriginalString);Assert.Contains("gaps=split",request.RequestUri.OriginalString);Assert.Contains("timestamps=",request.RequestUri.OriginalString);return Reply(3,true);});
        var result=await client.Match(input,default);
        Assert.Equal(3,result.InputPointCount);Assert.Equal(2,result.MatchedPointCount);Assert.Equal(1,result.UnmatchedPointCount);
        Assert.Equal(3,result.GeometryPointCount);Assert.Equal(2,result.SimplifiedPointCount);Assert.Equal(0.9,result.Segments[0].Confidence);
        Assert.Equal(original,input.Track.GetRawText());
    }
    [Fact]
    public async Task BatchesOverlapWithoutDoubleCountingInputOrConnectingSegments()
    {
        var counts=new List<int>();var client=Client(request=>{var count=request.RequestUri!.AbsolutePath.Split('/').Last().Split(';').Length;counts.Add(count);return Reply(count);});
        var result=await client.Match(Input(102),default);
        Assert.Equal(new[]{100,3},counts);Assert.Equal(102,result.MatchedPointCount);Assert.Equal(2,result.Segments.Length);
    }
    [Fact]
    public async Task NoMatchAndMalformedRepliesDoNotReturnFakeRoutes()
    {
        var client=Client(_=>new(HttpStatusCode.OK){Content=new StringContent("{\"code\":\"NoMatch\"}")});
        Assert.Equal(422,(await Assert.ThrowsAsync<ManagementException>(()=>client.Match(Input(),default))).Status);
        client=Client(_=>new(HttpStatusCode.OK){Content=new StringContent("{\"code\":\"Ok\"}")});
        Assert.Equal(502,(await Assert.ThrowsAsync<ManagementException>(()=>client.Match(Input(),default))).Status);
        Assert.Equal(400,(await Assert.ThrowsAsync<ManagementException>(()=>client.Match(Input() with{ToleranceMeters=-1},default))).Status);
    }
    [Fact]
    public async Task StationarySnappedVerticesAreRetained()
    {
        var input=Input();input=input with{Track=JsonDocument.Parse(input.Track.GetRawText().Replace("\"speed\":20","\"speed\":0")).RootElement.Clone()};
        var result=await Client(_=>Reply(3)).Match(input,default);
        Assert.Equal(3,result.SimplifiedPointCount);
    }
    [Fact]
    public void SimplificationKeepsTurnsAndEndpointsAndCanBeDisabled()
    {
        double[][] line=[[30,50],[30.0001,50],[30.0002,50],[30.0002,50.0002],[30.0002,50.0004]];
        var simplified=TrackMatching.Simplify(line,2);
        Assert.Equal(3,simplified.Length);Assert.Equal(line[0],simplified[0]);Assert.Equal(line[2],simplified[1]);Assert.Equal(line[^1],simplified[^1]);
        Assert.Equal(line,TrackMatching.Simplify(line,0));
    }
}
