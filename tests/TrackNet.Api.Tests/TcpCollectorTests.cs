using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TrackNet.Gps;
using Xunit;

namespace TrackNet.Api.Tests;

public sealed class TcpCollectorTests
{
    private static TcpCollector Create(IConfiguration configuration) =>
        new(IPAddress.Loopback, 0, (_, _) => Task.CompletedTask,
            NullLogger<TcpCollector>.Instance, configuration: configuration);

    [Fact]
    public void DefaultsAllowLargeFleets()
    {
        using var collector = Create(new ConfigurationManager());
        Assert.Equal(1024, collector.MaxConnections);
        Assert.Equal(1024, collector.Backlog);
    }

    [Fact]
    public void SessionLimitAndListenQueueAreIndependent()
    {
        using var collector = Create(new ConfigurationManager
        {
            ["Receiver:MaxConnections"] = "256",
            ["Receiver:Backlog"] = "64"
        });
        Assert.Equal(256, collector.MaxConnections);
        Assert.Equal(64, collector.Backlog);
    }

    [Theory]
    [InlineData("Receiver:MaxConnections", "0")]
    [InlineData("Receiver:Backlog", "-1")]
    public void RejectsInvalidLimitAtStartup(string key, string value)
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            Create(new ConfigurationManager { [key] = value }));
        Assert.Contains(key, error.Message);
    }
}
