using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TrackNet.Api.Modules;
using TrackNet.Gps;
using Xunit;

namespace TrackNet.Api.Tests;
public sealed class ModuleConnectionsTests
{
    [Fact]
    public void ConnectionsAreLocalAndRemainOnlineUntilLastSessionCloses()
    {
        var registry = new CollectorConnections();
        Assert.Empty(registry.Snapshot());
        var first = registry.Connected(12);
        var second = registry.Connected(12);
        using var other = registry.Connected(13);
        Assert.Equal(new[]{12,13}, registry.Snapshot());
        first.Dispose(); first.Dispose();
        Assert.Equal(new[]{12,13}, registry.Snapshot());
        second.Dispose();
        Assert.Equal(new[]{13}, registry.Snapshot());
        Assert.Empty(new CollectorConnections().Snapshot());
    }
    private sealed class Store : IGpsStore
    {
        public Task<GpsDevice?> Resolve(GpsIdentity identity, CancellationToken ct) => Task.FromResult<GpsDevice?>(new(identity, 42, null));
        public Task Save(GpsDevice device, GpsRecord[] records, CancellationToken ct) => Task.CompletedTask;
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RealCollectorSessionsPublishPresenceAndRemoveItOnDisconnect(bool vitex)
    {
        var registry = new CollectorConnections();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var server = Task.Run(async () =>
        {
            using var socket = await listener.AcceptTcpClientAsync(deadline.Token);
            try
            {
                if (vitex) await new TrackNet.Collectors.VitexProto2.VitexReceiver(new Store(),registry).Run(socket.GetStream(),deadline.Token);
                else await new TrackNet.Collectors.Teltonika.TeltonikaSession(new Store(),registry).Run(socket.GetStream(),deadline.Token);
            }
            catch (IOException) { }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested) { }
        });
        using var client = new System.Net.Sockets.TcpClient();
        await client.ConnectAsync(IPAddress.Loopback,((IPEndPoint)listener.LocalEndpoint).Port,deadline.Token);
        if (vitex)
        {
            await using var packets = new Vitex.Transport.PacketConnection(client.GetStream(), leaveOpen:true);
            await packets.SendAsync(new(1,Vitex.Protocol.PacketFlags.WaitAnswer,[Vitex.Protocol.Blocks.Registration(new(123,0x21,1,1,0))]),TimeSpan.FromSeconds(2),deadline.Token);
            await packets.ReceiveAsync(TimeSpan.FromSeconds(2),deadline.Token);
            while(registry.Snapshot().Length==0) await Task.Delay(10,deadline.Token);
        }
        else
        {
            await client.GetStream().WriteAsync(new byte[]{0,15}.Concat(System.Text.Encoding.ASCII.GetBytes("123456789012345")).ToArray(),deadline.Token);
            var ack = new byte[1]; await client.GetStream().ReadExactlyAsync(ack,deadline.Token); Assert.Equal(1,ack[0]);
            while(registry.Snapshot().Length==0) await Task.Delay(10,deadline.Token);
        }
        Assert.Equal(new[]{42},registry.Snapshot());
        client.Close();
        await server.WaitAsync(deadline.Token);
        Assert.Empty(registry.Snapshot());
    }
    private sealed class Handler : HttpMessageHandler
    {
        public bool Available = true;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("test-secret", request.Headers.GetValues("X-Collector-Key").Single());
            return Task.FromResult(new HttpResponseMessage(Available ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable)
                { Content = new StringContent("[12,13]", System.Text.Encoding.UTF8, "application/json") });
        }
    }
    [Fact]
    public async Task ApiNeverReusesOnlineSnapshotWhenCollectorBecomesUnavailable()
    {
        using var handler = new Handler(); using var client = new HttpClient(handler);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
            { ["Connections:Key"]="test-secret", ["Connections:Collectors:0"]="http://receiver" }).Build();
        var service = new ModuleConnections(client, config, NullLogger<ModuleConnections>.Instance);
        Assert.Equal(new[]{12,13}, (await service.Read(default)).Order());
        handler.Available = false;
        Assert.Empty(await service.Read(default));
        handler.Available = true;
        Assert.Equal(2, (await service.Read(default)).Count);
    }
}
