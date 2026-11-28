using System.Net;
using Microsoft.Extensions.Configuration;
using TrackNet.Api.SavedRoutes;
using TrackNet.Api.Users;
using Xunit;

namespace TrackNet.Api.Tests;

public sealed class NominatimTests
{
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
