using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TrackNet.Api.Modules;
using TrackNet.Gps;
using Xunit;

namespace TrackNet.Api.Tests;
public sealed class ModuleConnectionsTests
{
    [Fact]
    public async Task ReplacementCancelsOnlyThePreviousOwner()
    {
        var registry = new CollectorConnections();
        Assert.Empty(registry.Snapshot());
        using var old = new CancellationTokenSource();
        using var current = new CancellationTokenSource();
        using var unrelated = new CancellationTokenSource();
        var first = await registry.ConnectedAsync(12, old);
        using var other = await registry.ConnectedAsync(13, unrelated);
        var second = await registry.ConnectedAsync(12, current);
        Assert.True(old.IsCancellationRequested);
        Assert.False(current.IsCancellationRequested);
        Assert.False(unrelated.IsCancellationRequested);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => registry.ConnectedAsync(12, old).AsTask());
        Assert.False(current.IsCancellationRequested);
        Assert.Equal(new[]{12,13}, registry.Snapshot());
        first.Dispose(); first.Dispose();
        Assert.Equal(new[]{12,13}, registry.Snapshot());
        second.Dispose();
        Assert.Equal(new[]{13}, registry.Snapshot());
        Assert.Empty(new CollectorConnections().Snapshot());
    }
    [Fact]
    public async Task DelayedCleanupCannotRemoveThirdConnection()
    {
        var registry = new CollectorConnections();
        using var first = new CancellationTokenSource();
        using var second = new CancellationTokenSource();
        using var third = new CancellationTokenSource();
        using var original = await registry.ConnectedAsync(12, first);
        using var release = new ManualResetEventSlim();
        using var callback = first.Token.Register(() => release.Wait(TimeSpan.FromSeconds(5)));
        var pending = registry.ConnectedAsync(12, second).AsTask();
        using var latest = await registry.ConnectedAsync(12, third);
        release.Set();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.True(second.IsCancellationRequested);
        Assert.False(third.IsCancellationRequested);
        Assert.Equal(new[] { 12 }, registry.Snapshot());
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
    [Theory]
    [InlineData("Proto2")]
    [InlineData("Teltonika")]
    [InlineData("Gl200")]
    [InlineData("ITrackA1")]
    public Task NewRegistrationReplacesOldSocket(string protocol)
    {
        var registry = new CollectorConnections();
        var store = new Store();
        Func<Stream, CancellationToken, Task> run = protocol switch
        {
            "Proto2" => new Collectors.VitexProto2.VitexReceiver(store, registry).Run,
            "Gl200" => new Collectors.Gl200.Gl200Session(store, registry).Run,
            "ITrackA1" => new Collectors.ITrackA1.ITrackA1Session(store, registry).Run,
            _ => new Collectors.Teltonika.TeltonikaSession(store, registry).Run
        };
        return VerifyReconnect(registry, 42, run, async (stream, ct) =>
        {
            if (protocol == "Proto2")
            {
                await using var packets = new Vitex.Transport.PacketConnection(stream, leaveOpen: true);
                await packets.SendAsync(new(1, Vitex.Protocol.PacketFlags.WaitAnswer,
                    [Vitex.Protocol.Blocks.Registration(new(123, 0x21, 1, 1, 0))]), TimeSpan.FromSeconds(2), ct);
                await packets.ReceiveAsync(TimeSpan.FromSeconds(2), ct);
                return;
            }
            var (frame, size) = protocol switch
            {
                "Gl200" => (System.Text.Encoding.ASCII.GetBytes(Gl200Tests.Position), 11),
                "ITrackA1" => (ITrackA1Tests.Frame(heartbeat: true), 6),
                _ => ("\0\u000f123456789012345"u8.ToArray(), 1)
            };
            await stream.WriteAsync(frame, ct);
            await stream.ReadExactlyAsync(new byte[size], ct);
        });
    }

    internal static async Task VerifyReconnect(CollectorConnections registry, int moduleId,
        Func<Stream, CancellationToken, Task> run, Func<Stream, CancellationToken, Task> register)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var ct = deadline.Token;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = (IPEndPoint)listener.LocalEndpoint;
        async Task Serve()
        {
            using var socket = await listener.AcceptTcpClientAsync(ct);
            try { await run(socket.GetStream(), ct); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            catch (EndOfStreamException) { }
        }
        var first = Serve();
        using var old = new TcpClient();
        await old.ConnectAsync(endpoint, ct);
        await register(old.GetStream(), ct);
        while (registry.Snapshot().Length == 0) await Task.Delay(10, ct);
        var second = Serve();
        using var current = new TcpClient();
        await current.ConnectAsync(endpoint, ct);
        await register(current.GetStream(), ct);
        await first.WaitAsync(ct);
        Assert.Equal(0, await old.GetStream().ReadAsync(new byte[1], ct));
        Assert.Equal(new[] { moduleId }, registry.Snapshot());
        Assert.False(second.IsCompleted);
        current.Close();
        await second.WaitAsync(ct);
        Assert.Empty(registry.Snapshot());
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 29, 22, 1, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task MonitoringUsesTrackerIntervalsLocalCalendarAndOnlyTheCurrentSocket()
    {
        var clock = new Clock();
        var reception = new GpsReception(clock);
        var registry = new CollectorConnections();
        using var first = new CancellationTokenSource();
        using var owner = await registry.ConnectedAsync(12, first, reception);
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
        reception.Configure(30, 180);
        Assert.Equal("waiting", registry.Details().Single().GpsIssue!.Code);
        var fix = new GpsRecord(clock.Now.AddMinutes(-2), 50, 30, 0, 5, 0, 0);
        reception.Observe(clock.Now, fix, [], fix.Time, zone);
        var previous = registry.Details().Single().GpsIssue!;
        Assert.Equal("archive", previous.Code);
        Assert.Equal(1, previous.ArchiveDays);
        Assert.Equal(23, previous.DeviceTime!.Value.Hour);
        var today = fix with { Time = clock.Now.AddSeconds(-50), Speed = 5 };
        reception.Observe(clock.Now, today, [], today.Time, zone);
        Assert.Equal("archive", reception.Snapshot()!.Code);
        Assert.Equal(0, reception.Snapshot()!.ArchiveDays);
        reception.Observe(clock.Now, fix with { Time = clock.Now }, [], clock.Now, zone);
        clock.Now = clock.Now.AddSeconds(100);
        Assert.Null(reception.Snapshot());
        clock.Now = clock.Now.AddSeconds(91);
        Assert.Equal(180, reception.Snapshot()!.IntervalSeconds);
        using var next = new CancellationTokenSource();
        using var replacement = await registry.ConnectedAsync(12, next, new GpsReception(clock));
        Assert.Null(registry.Details().Single().GpsIssue);
        replacement.Dispose();
        Assert.Empty(registry.Details());
    }

    private sealed class Handler : HttpMessageHandler
    {
        public bool Available = true;
        public string Body = "[12,13]";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("test-secret", request.Headers.GetValues("X-Collector-Key").Single());
            return Task.FromResult(new HttpResponseMessage(Available ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable)
                { Content = new StringContent(Body, System.Text.Encoding.UTF8, "application/json") });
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
        handler.Body = """[{"moduleId":12,"gpsIssue":{"code":"missing","reasons":[],"intervalSeconds":30,"silenceSeconds":51}}]""";
        Assert.Equal("missing", (await service.ReadDetails(default))[12]!.Code);
    }
}
