using System.Net;
using Microsoft.Extensions.Configuration;
using TrackNet.Api.SavedRoutes;
using TrackNet.Api.Users;
using Xunit;

namespace TrackNet.Api.Tests;

public sealed class OsrmTests
{
    public const string Response = """
        {"code":"Ok","routes":[{"distance":1200,"duration":180,"geometry":{"type":"LineString","coordinates":[[30.52,50.45],[30.53,50.46]]},"legs":[{"steps":[{"name":"Хрещатик","distance":1200,"duration":180,"maneuver":{"type":"turn","modifier":"right"}}]}]}]}
        """;
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(send(request));
    }
    private static OsrmClient Client(Func<HttpRequestMessage, HttpResponseMessage> send, string? url = "http://osrm.test") => new(new HttpClient(new Handler(send)), new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Routing:BaseUrl"] = url }).Build());
    private static RoadRequest Input => new([new(50.45, 30.52), new(50.46, 30.53)]);
    [Fact]
    public async Task RoutesUseLongitudeFirstAndReturnGeometryAndDirections()
    {
        var client = Client(request => {
            Assert.Contains("/route/v1/driving/30.52,50.45;30.53,50.46?", request.RequestUri!.OriginalString);
            Assert.Contains("radiuses=1000;1000", request.RequestUri.OriginalString);
            return new(HttpStatusCode.OK) { Content = new StringContent(Response) };
        });
        var result = await client.Calculate(Input, default);
        Assert.Equal(1200, result.Distance); Assert.Equal(180, result.Duration);
        Assert.Equal(30.52, result.Coordinates[0][0]); Assert.Equal("right", result.Steps[0].Modifier);
    }
    [Fact]
    public async Task LegGeometryIsReturnedForSelectingIndividualEdges()
    {
        var body=Response.Replace("\"name\":\"Хрещатик\"", "\"geometry\":{\"coordinates\":[[30.52,50.45],[30.53,50.46]]},\"name\":\"Хрещатик\"");
        var result=await Client(_=>new(HttpStatusCode.OK){Content=new StringContent(body)}).Calculate(Input,default);
        Assert.NotNull(result.Legs);Assert.Single(result.Legs);Assert.Equal(2,result.Legs[0].Length);
        Assert.Equal(result.Coordinates[0],result.Legs[0][0]);Assert.Equal(result.Coordinates[^1],result.Legs[0][^1]);
    }
    [Fact]
    public async Task InvalidInputsAndMissingConfigurationDoNotCallUpstream()
    {
        var client = Client(_ => throw new Exception("Must not call upstream"));
        foreach (var input in new[] { new RoadRequest(null), new([]), new([null, new(50, 30)]), new([new(null, 30), new(50, 30)]), new([new(91, 30), new(50, 30)]), new([new(50, double.NaN), new(50, 30)]), new(Enumerable.Repeat<RoadPoint?>(new(50, 30), 101).ToArray()) })
            Assert.Equal(400, (await Assert.ThrowsAsync<ManagementException>(() => client.Calculate(input, default))).Status);
        Assert.Equal(503, (await Assert.ThrowsAsync<ManagementException>(() => Client(_ => throw new Exception(), null).Calculate(Input, default))).Status);
    }
    [Theory]
    [InlineData("{\"code\":\"NoRoute\"}", 422)]
    [InlineData("{\"code\":\"NoSegment\"}", 422)]
    [InlineData("{\"code\":\"TooBig\"}", 422)]
    [InlineData("<html>bad gateway</html>", 502)]
    [InlineData("{\"code\":\"Ok\",\"routes\":[]}", 502)]
    public async Task UpstreamFailuresAreMappedToSafeErrors(string body, int expected)
    {
        var client = Client(_ => new(HttpStatusCode.OK) { Content = new StringContent(body) });
        Assert.Equal(expected, (await Assert.ThrowsAsync<ManagementException>(() => client.Calculate(Input, default))).Status);
    }
    [Fact]
    public async Task NetworkTimeoutAndMalformedGeometryAreHandled()
    {
        Assert.Equal(504, (await Assert.ThrowsAsync<ManagementException>(() => Client(_ => throw new TaskCanceledException()).Calculate(Input, default))).Status);
        Assert.Equal(502, (await Assert.ThrowsAsync<ManagementException>(() => Client(_ => throw new HttpRequestException()).Calculate(Input, default))).Status);
        var invalid = Response.Replace("30.52,50.45", "181,50.45");
        Assert.Equal(502, (await Assert.ThrowsAsync<ManagementException>(() => Client(_ => new(HttpStatusCode.OK) { Content = new StringContent(invalid) }).Calculate(Input, default))).Status);
    }
}
