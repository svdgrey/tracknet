using System.Net;
using System.Net.Sockets;
using Vitex.Protocol;
using Vitex.Transport;
using Xunit;

namespace Vitex.Tests;

public sealed class TransportTests
{
    private static readonly TimeSpan Deadline=TimeSpan.FromSeconds(5);
    [Fact]
    public async Task TcpFragmentsAndCoalescedFramesAreReadExactly()
    {
        await using var pair=await Pair.Open(); var codec=new PacketCodec(); var packet=new Packet(42,PacketFlags.WaitAnswer,[Block.Scalar(9,1)]); var bytes=codec.Encode(packet);
        var receiving=pair.Server.ReceiveAsync(Deadline);
        foreach(var b in bytes) await pair.ClientStream.WriteAsync(new byte[]{b});
        Assert.Equal(42,(await receiving).Number);
        await pair.ClientStream.WriteAsync(bytes.Concat(bytes).ToArray()); Assert.Equal(42,(await pair.Server.ReceiveAsync(Deadline)).Number); Assert.Equal(42,(await pair.Server.ReceiveAsync(Deadline)).Number);
    }
    [Fact]
    public async Task TruncationTimeoutAndConcurrentReadersAreSafe()
    {
        await using var pair=await Pair.Open();
        var first=pair.Server.ReceiveAsync(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>pair.Server.ReceiveAsync(Deadline));
        await pair.ClientStream.WriteAsync(new byte[]{0xD8,0,10,1});
        await Assert.ThrowsAsync<TimeoutException>(()=>first);
        await Assert.ThrowsAsync<ObjectDisposedException>(()=>pair.Server.ReceiveAsync(Deadline));
    }
    [Fact]
    public async Task HandlerMustFinishBeforeAckAndNeedTimeIsAdded()
    {
        await using var pair=await Pair.Open(); await using var session=new ProtocolSession(pair.Server,new(){IncludeTime=true});
        var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var run=session.RunAsync(async (_,ct)=>{ started.SetResult(); await release.Task.WaitAsync(ct); return new PacketResponse([],true); });
        await pair.Client.SendAsync(new(9,PacketFlags.WaitAnswer|PacketFlags.Synchronize,[]),Deadline);
        await started.Task.WaitAsync(Deadline); var answer=pair.Client.ReceiveAsync(Deadline); Assert.False(answer.IsCompleted);
        release.SetResult(); var result=await answer; Assert.Equal(9,result.Number); Assert.True(result.Flags.HasFlag(PacketFlags.Answer|PacketFlags.Synchronize|PacketFlags.KeepConnection)); Assert.Single(result.Blocks); Assert.Equal(8,result.Blocks[0].Type);
        await Stop(session,run);
    }
    [Fact]
    public async Task RequestQueueCorrelatesNumbersAndIgnoresUnrelatedAnswers()
    {
        await using var pair=await Pair.Open(); await using var session=new ProtocolSession(pair.Server);
        var run=session.RunAsync((_,_)=>Task.FromResult<PacketResponse?>(new([])));
        var one=session.RequestAsync([Blocks.Query([new(3)])]); var two=session.RequestAsync([Blocks.Query([new(4)])]);
        var first=await pair.Client.ReceiveAsync(Deadline);
        await pair.Client.SendAsync(new((byte)(first.Number+20),PacketFlags.Answer,[]),Deadline); Assert.False(one.IsCompleted);
        await pair.Client.SendAsync(first.Reply([Blocks.Digits(BlockType.Imei,"123456789012345")]),Deadline); Assert.Equal(first.Number,(await one).Number);
        var second=await pair.Client.ReceiveAsync(Deadline); Assert.NotEqual(first.Number,second.Number); await pair.Client.SendAsync(second.Reply([]),Deadline); Assert.Equal(second.Number,(await two).Number);
        await Stop(session,run);
    }
    [Fact]
    public async Task RequestTimeoutClosesConnectionInsteadOfReusingAmbiguousNumber()
    {
        await using var pair=await Pair.Open(); await using var session=new ProtocolSession(pair.Server,new(){RequestTimeout=TimeSpan.FromMilliseconds(100)});
        var run=session.RunAsync((_,_)=>Task.FromResult<PacketResponse?>(new([])));
        await Assert.ThrowsAsync<TimeoutException>(()=>session.RequestAsync([]));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>session.RequestAsync([])); await Stop(session,run);
    }
    [Fact]
    public async Task ProcessingFailureDoesNotSendSuccess()
    {
        await using var pair=await Pair.Open(); await using var session=new ProtocolSession(pair.Server);
        var run=session.RunAsync((_,_)=>throw new InvalidOperationException("Application rejected data"));
        await pair.Client.SendAsync(new(1,PacketFlags.WaitAnswer,[]),Deadline);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>run);
        await Assert.ThrowsAsync<EndOfStreamException>(()=>pair.Client.ReceiveAsync(Deadline));
    }
    [Fact]
    public async Task WrongSynchronizationReplyFailsTheRequest()
    {
        await using var pair=await Pair.Open(); await using var session=new ProtocolSession(pair.Server);
        var run=session.RunAsync((_,_)=>Task.FromResult<PacketResponse?>(new([])));
        var pending=session.RequestAsync([],synchronize:true); var request=await pair.Client.ReceiveAsync(Deadline);
        await pair.Client.SendAsync(new(request.Number,PacketFlags.Answer,[]),Deadline);
        await Assert.ThrowsAsync<ProtocolException>(()=>pending); await Stop(session,run);
    }
    [Fact]
    public async Task FireAndForgetDoesNotProduceAckAndOutgoingTimeDoesNotRemoveApplicationTime()
    {
        await using var pair=await Pair.Open(); await using var session=new ProtocolSession(pair.Server,new(){IncludeTime=true});
        var handled=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var run=session.RunAsync((_,_)=>{handled.SetResult(); return Task.FromResult<PacketResponse?>(new([]));});
        await pair.Client.SendAsync(new(1,PacketFlags.None,[]),Deadline); await handled.Task.WaitAsync(Deadline);
        await session.SendAsync([Blocks.UpdateMarker(),Blocks.Time(DateTimeOffset.FromUnixTimeSeconds(100))]);
        var sent=await pair.Client.ReceiveAsync(Deadline); Assert.False(sent.Flags.HasFlag(PacketFlags.Answer));
        Assert.Equal(new byte[]{8,6,8},sent.Blocks.Select(b=>b.Type)); Assert.Equal(100,Blocks.ReadTime(sent.Blocks[2]).ToUnixTimeSeconds());
        await Stop(session,run);
    }
    [Fact]
    public async Task OnlineIdleSessionSendsSynchronizationRequest()
    {
        await using var pair=await Pair.Open(); await using var session=new ProtocolSession(pair.Server,new(){Online=true,InactivityTimeout=TimeSpan.FromSeconds(21)});
        var run=session.RunAsync((_,_)=>Task.FromResult<PacketResponse?>(new([])));
        var ping=await pair.Client.ReceiveAsync(Deadline); Assert.True(ping.Flags.HasFlag(PacketFlags.WaitAnswer|PacketFlags.Synchronize));
        await pair.Client.SendAsync(ping.Reply([]),Deadline); await Stop(session,run);
    }
    [Theory]
    [InlineData(AuthorizationResult.Accepted)]
    [InlineData(AuthorizationResult.AcceptedDataRejected)]
    [InlineData(AuthorizationResult.Denied)]
    public async Task RegistrationUsesSpecResultCodesAndDefaultTimeouts(AuthorizationResult status)
    {
        await using var pair=await Pair.Open();
        var register=new Registration(123,0x42,1,2,BehaviorFlags.NeedTime|BehaviorFlags.Online);
        var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var accepted=DeviceRegistration.AcceptAsync(pair.Server,async (reg,packet,ct)=>{ Assert.Equal(register,reg); Assert.Equal(12,packet.Number); started.SetResult(); await release.Task.WaitAsync(ct); return status; });
        await pair.Client.SendAsync(new(12,PacketFlags.WaitAnswer,[Blocks.Registration(register)]),Deadline);
        await started.Task.WaitAsync(Deadline); var answer=pair.Client.ReceiveAsync(Deadline); Assert.False(answer.IsCompleted); release.SetResult();
        var reply=await answer; Assert.Equal(status,Blocks.ReadAuthorization(reply.Blocks.Single(b=>b.Type==2))); Assert.Equal(new Timeouts(30,300),Blocks.ReadTimeouts(reply.Blocks.Single(b=>b.Type==7))); Assert.Contains(reply.Blocks,b=>b.Type==8);
        var device=await accepted; if(status==AuthorizationResult.Denied) Assert.Null(device); else { Assert.NotNull(device); Assert.True(DeviceRegistration.Options(device).IncludeTime); }
    }
    [Fact]
    public async Task MissingRegistrationGetsExplicitDenial()
    {
        await using var pair=await Pair.Open(); var accepted=DeviceRegistration.AcceptAsync(pair.Server,(_,_,_)=>throw new Exception("Must not authorize"));
        await pair.Client.SendAsync(new(1,PacketFlags.WaitAnswer,[]),Deadline); var reply=await pair.Client.ReceiveAsync(Deadline); Assert.Equal(AuthorizationResult.MissingRegistration,Blocks.ReadAuthorization(Assert.Single(reply.Blocks))); Assert.Null(await accepted);
    }
    [Fact]
    public async Task IncomingQueueIsBounded()
    {
        await using var pair=await Pair.Open(); await using var session=new ProtocolSession(pair.Server,new(){IncomingCapacity=1});
        var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var run=session.RunAsync(async (_,ct)=>{ started.TrySetResult(); await Task.Delay(Timeout.InfiniteTimeSpan,ct); return new PacketResponse([]); });
        await pair.Client.SendAsync(new(1,PacketFlags.WaitAnswer,[]),Deadline); await started.Task.WaitAsync(Deadline);
        await pair.Client.SendAsync(new(2,PacketFlags.WaitAnswer,[]),Deadline); await pair.Client.SendAsync(new(3,PacketFlags.WaitAnswer,[]),Deadline);
        await Assert.ThrowsAsync<IOException>(()=>run.WaitAsync(Deadline));
    }
    private static async Task Stop(ProtocolSession session,Task run)
    { await session.DisposeAsync(); try { await run.WaitAsync(Deadline); } catch(Exception ex) when(ex is OperationCanceledException or IOException or ObjectDisposedException) {} }
    private sealed class Pair(TcpClient client,TcpClient server) : IAsyncDisposable
    {
        public NetworkStream ClientStream {get;}=client.GetStream();
        public PacketConnection Client {get;}=new(client.GetStream());
        public PacketConnection Server {get;}=new(server.GetStream());
        public static async Task<Pair> Open()
        {
            using var listener=new TcpListener(IPAddress.Loopback,0); listener.Start(); var client=new TcpClient();
            var connecting=client.ConnectAsync(IPAddress.Loopback,((IPEndPoint)listener.LocalEndpoint).Port); var server=await listener.AcceptTcpClientAsync(); await connecting; return new(client,server);
        }
        public async ValueTask DisposeAsync(){ await Client.DisposeAsync(); await Server.DisposeAsync(); client.Dispose(); server.Dispose(); }
    }
}
