using System.Net;
using Microsoft.Extensions.Configuration;
using TrackNet.Api.SavedRoutes;
using TrackNet.Api.Users;
using Xunit;

namespace TrackNet.Api.Tests;

public sealed class NominatimTests
{
    [Fact]
    public async Task LegacyStopAddressUsesSeparateFieldsAndOriginalQueryParameters()
    {
        var client=Client(request=>{
            Assert.Contains("format=json&",request.RequestUri!.OriginalString);
            Assert.Contains("accept-language=ua&zoom=18&addressdetails=1",request.RequestUri.OriginalString);
            return new(HttpStatusCode.OK){Content=new StringContent("""{"address":{"city":"Київ","road":"Хрещатик","house_number":"001","town":"Ignored"}}""")};
        });
        Assert.Equal(new StopAddress("Київ","Хрещатик","001"),await client.ReverseStop(50,30,default));
        Assert.Equal(new StopAddress("","",""),await Client(_=>new(HttpStatusCode.OK){Content=new StringContent("""{"address":{"town":"No city fallback in legacy report"}}""")}).ReverseStop(50,30,default));
        Assert.Null(await client.ReverseStop(91,30,default));
    }
    public const string Response = """[{"display_name":"Хрещатик, Київ","lat":"50.45","lon":"30.52"}]""";
    [Fact]
    public async Task ReportLocationsCacheAddressesAndFallBackWithoutCallingPublicService()
    {
        var calls = 0;
        var resolver = new TrackNet.Api.Monitoring.ReportLocations(Client(request => {
            calls++; Assert.Contains("/reverse?", request.RequestUri!.OriginalString); Assert.Contains("lat=0&lon=0", request.RequestUri.OriginalString);
            return new(HttpStatusCode.OK) { Content = new StringContent("{\"display_name\":\"Place\"}") };
        }));
        Assert.Equal("Place (0, 0)", await resolver.Resolve("0, 0", default));
        Assert.Equal("Place (0, 0)", await resolver.Resolve("0, 0", default)); Assert.Equal(1, calls);
        Assert.Null(await Client(_ => throw new Exception(), "https://nominatim.openstreetmap.org").Reverse(0, 0, default));
        Assert.Null(await Client(_ => new(HttpStatusCode.OK) { Content = new StringContent("[]") }).Reverse(0, 0, default));
        Assert.Null(await Client(_ => throw new HttpRequestException()).Reverse(0, 0, default));
        var unavailable = new TrackNet.Api.Monitoring.ReportLocations(Client(_ => { calls++; return new(HttpStatusCode.ServiceUnavailable); }));
        Assert.Equal("1, 2", await unavailable.Resolve("1, 2", default)); Assert.Equal("3, 4", await unavailable.Resolve("3, 4", default)); Assert.Equal(2, calls);
    }
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(send(request));
    }
    private static NominatimClient Client(Func<HttpRequestMessage, HttpResponseMessage> send, string? url = "http://nominatim.test") => new(new HttpClient(new Handler(send)), new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Geocoding:BaseUrl"] = url }).Build());
    [Fact]
    public async Task SearchEscapesQueryAndNormalizesCoordinates()
    {
        var query = "Хрещатик &limit=100, Київ";
        var client = Client(request => {
            Assert.EndsWith("&q=" + Uri.EscapeDataString(query), request.RequestUri!.OriginalString);
            Assert.Contains("limit=8", request.RequestUri.OriginalString);
            Assert.Contains("accept-language=uk", request.RequestUri.OriginalString);
            return new(HttpStatusCode.OK) { Content = new StringContent(Response) };
        });
        var result = Assert.Single(await client.Search(new(query), default));
        Assert.Equal(50.45, result.Lat); Assert.Equal(30.52, result.Lng); Assert.Equal("Хрещатик, Київ", result.Name);
        Assert.Empty(await Client(_ => new(HttpStatusCode.OK) { Content = new StringContent("[]") }).Search(new("Київ"), default));
    }
    [Fact]
    public async Task InvalidQueriesAndConfigurationDoNotSendRequests()
    {
        var client = Client(_ => throw new Exception("Must not call upstream"));
        foreach (var query in new string?[] { null, "", "  ", "a", "ab\ncd", new('a', 201) })
            Assert.Equal(400, (await Assert.ThrowsAsync<ManagementException>(() => client.Search(new(query), default))).Status);
        foreach (var url in new[] { null, "file:///tmp", "https://nominatim.openstreetmap.org", "http://server/?secret=1" })
            Assert.Equal(503, (await Assert.ThrowsAsync<ManagementException>(() => Client(_ => throw new Exception(), url).Search(new("Київ"), default))).Status);
    }
    [Fact]
    public async Task MapSearchRequestsPolygonOnlyWhenAskedAndStripsExtraProperties()
    {
        const string body = """[{"display_name":"Area","lat":"50","lon":"30","geojson":{"type":"Polygon","coordinates":[[[30,50],[31,50],[31,51],[30,50]]],"unexpected":"ignored"}}]""";
        var requested = false;
        var client = Client(request => {
            Assert.Equal(requested, request.RequestUri!.OriginalString.Contains("polygon_geojson=1"));
            return new(HttpStatusCode.OK) { Content = new StringContent(body) };
        });
        Assert.Null(Assert.Single(await client.Search(new("Area"), default)).Geometry);
        requested = true;
        var geometry = Assert.Single(await client.Search(new("Area", true), default)).Geometry!.Value;
        Assert.Equal("Polygon", geometry.GetProperty("type").GetString());
        Assert.Equal(30, geometry.GetProperty("coordinates")[0][0][0].GetDouble());
        Assert.False(geometry.TryGetProperty("unexpected", out _));
        var point = body.Replace("Polygon", "Point");
        Assert.Null(Assert.Single(await Client(_ => new(HttpStatusCode.OK) { Content = new StringContent(point) }).Search(new("Area", true), default)).Geometry);
    }
    [Theory]
    [InlineData("[]")]
    [InlineData("[[[30,50],[31,50],[31,51]]]")]
    [InlineData("[[[30,50],[31,50],[31,51],[32,50]]]")]
    [InlineData("[[[181,50],[31,50],[31,51],[181,50]]]")]
    [InlineData("[[[30,91],[31,50],[31,51],[30,91]]]")]
    [InlineData("[[[30,50,1],[31,50],[31,51],[30,50,1]]]")]
    [InlineData("[[[\"30\",50],[31,50],[31,51],[\"30\",50]]]")]
    public async Task MapSearchRejectsMalformedPolygons(string coordinates)
    {
        var body = "[{\"display_name\":\"Area\",\"lat\":\"50\",\"lon\":\"30\",\"geojson\":{\"type\":\"Polygon\",\"coordinates\":" + coordinates + "}}]";
        Assert.Equal(502, (await Assert.ThrowsAsync<ManagementException>(() => Client(_ => new(HttpStatusCode.OK) { Content = new StringContent(body) }).Search(new("Area", true), default))).Status);
    }
    [Theory]
    [InlineData("<html>error</html>")]
    [InlineData("{}")]
    [InlineData("[{\"display_name\":\"A\",\"lat\":\"91\",\"lon\":\"30\"}]")]
    [InlineData("[{\"display_name\":\"A\",\"lat\":\"NaN\",\"lon\":\"30\"}]")]
    [InlineData("[{\"display_name\":\"A\",\"lat\":\"50\"}]")]
    public async Task MalformedResponsesAreRejected(string body)
    {
        Assert.Equal(502, (await Assert.ThrowsAsync<ManagementException>(() => Client(_ => new(HttpStatusCode.OK) { Content = new StringContent(body) }).Search(new("Київ"), default))).Status);
    }
    [Fact]
    public async Task ServiceFailuresAndTimeoutsAreSafe()
    {
        Assert.Equal(504, (await Assert.ThrowsAsync<ManagementException>(() => Client(_ => throw new TaskCanceledException()).Search(new("Київ"), default))).Status);
        Assert.Equal(502, (await Assert.ThrowsAsync<ManagementException>(() => Client(_ => throw new HttpRequestException()).Search(new("Київ"), default))).Status);
        Assert.Equal(429, (await Assert.ThrowsAsync<ManagementException>(() => Client(_ => new(HttpStatusCode.TooManyRequests)).Search(new("Київ"), default))).Status);
        Assert.Equal(502, (await Assert.ThrowsAsync<ManagementException>(() => Client(_ => new(HttpStatusCode.ServiceUnavailable)).Search(new("Київ"), default))).Status);
    }
}
