using System.Collections.Concurrent;
using System.Threading.Channels;
using Vitex.Protocol;

namespace Vitex.Transport;

public sealed record SessionOptions
{
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan InactivityTimeout { get; init; } = TimeSpan.FromMinutes(5);
    public bool Online { get; init; }
    public bool IncludeTime { get; init; }
    public bool KeepConnection { get; init; }
    public int IncomingCapacity { get; init; } = 32;
}
public sealed record PacketResponse(IReadOnlyList<Block> Blocks, bool KeepConnection = false);

/// <summary>Duplex session: one queued outbound request, bounded inbound processing, no implicit retries.</summary>
public sealed class ProtocolSession : IAsyncDisposable
{
    private sealed record Pending(bool Synchronize, TaskCompletionSource<Packet> Completion);
    private readonly PacketConnection connection;
    private readonly SessionOptions options;
    private readonly CancellationTokenSource stop = new();
    private readonly SemaphoreSlim requestGate = new(1);
    private readonly ConcurrentDictionary<byte, Pending> pending = new();
    private int sequence, running;
    private long lastReceived = Environment.TickCount64;
    public ProtocolSession(PacketConnection connection, SessionOptions? options = null)
    {
        this.connection = connection; this.options = options ?? new();
        if (this.options.RequestTimeout <= TimeSpan.Zero || this.options.RequestTimeout > TimeSpan.FromHours(18) || this.options.InactivityTimeout <= TimeSpan.FromSeconds(20) || this.options.InactivityTimeout > TimeSpan.FromHours(18) || this.options.IncomingCapacity is < 1 or > 1024) throw new ArgumentOutOfRangeException(nameof(options));
    }
    private Packet WithTime(Packet packet) => !options.IncludeTime ? packet : new(packet.Number, packet.Flags, new[] { Blocks.Time(DateTimeOffset.UtcNow) }.Concat(packet.Blocks));
    public Task SendAsync(IEnumerable<Block> blocks, bool keepConnection = false, CancellationToken ct = default)
    {
        EnsureRunning(); var flags = keepConnection || options.KeepConnection ? PacketFlags.KeepConnection : PacketFlags.None;
        return connection.SendAsync(WithTime(new(unchecked((byte)Interlocked.Increment(ref sequence)), flags, blocks)), options.RequestTimeout, ct);
    }
    public async Task<Packet> RequestAsync(IEnumerable<Block> blocks, bool synchronize = false, CancellationToken ct = default)
    {
        EnsureRunning(); using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, stop.Token);
        await requestGate.WaitAsync(linked.Token);
        var number = unchecked((byte)Interlocked.Increment(ref sequence));
        var completion = new TaskCompletionSource<Packet>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            EnsureRunning(); pending[number] = new(synchronize, completion);
            var flags = PacketFlags.WaitAnswer | (synchronize ? PacketFlags.Synchronize : PacketFlags.None) | (options.KeepConnection ? PacketFlags.KeepConnection : PacketFlags.None);
            await connection.SendAsync(WithTime(new(number, flags, blocks)), options.RequestTimeout, linked.Token);
            return await completion.Task.WaitAsync(options.RequestTimeout, linked.Token);
        }
        catch { stop.Cancel(); await connection.DisposeAsync(); throw; } // Never recycle a timed-out packet number on the same connection.
        finally { pending.TryRemove(number, out _); requestGate.Release(); }
    }
    private void EnsureRunning() { if (running != 1 || stop.IsCancellationRequested) throw new InvalidOperationException("Session is not running."); }
    public async Task RunAsync(Func<Packet, CancellationToken, Task<PacketResponse?>> handler, CancellationToken ct = default)
    {
        if (Interlocked.CompareExchange(ref running, 1, 0) != 0) throw new InvalidOperationException("Session can only run once.");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, stop.Token);
        var queue = Channel.CreateBounded<Packet>(new BoundedChannelOptions(options.IncomingCapacity) { SingleReader = true, SingleWriter = true });
        async Task Receive()
        {
            while (true)
            {
                var packet = await connection.ReceiveAsync(options.InactivityTimeout, linked.Token); Interlocked.Exchange(ref lastReceived, Environment.TickCount64);
                if (packet.Flags.HasFlag(PacketFlags.Answer))
                {
                    if (!pending.TryRemove(packet.Number, out var request)) continue; // Unsolicited or duplicate answer.
                    if (packet.Flags.HasFlag(PacketFlags.Synchronize) != request.Synchronize) { var error = new ProtocolException(ProtocolError.InvalidFlags, "Reply synchronization flag differs from request."); request.Completion.TrySetException(error); throw error; }
                    request.Completion.TrySetResult(packet);
                }
                else if (!queue.Writer.TryWrite(packet)) throw new IOException("Incoming packet queue is full.");
            }
        }
        async Task Process()
        {
            await foreach (var packet in queue.Reader.ReadAllAsync(linked.Token))
            {
                var response = await handler(packet, linked.Token).WaitAsync(linked.Token);
                if (packet.Flags.HasFlag(PacketFlags.WaitAnswer) && response != null)
                {
                    var answer = packet.Reply(response.Blocks);
                    if (response.KeepConnection || options.KeepConnection) answer = new(answer.Number, answer.Flags | PacketFlags.KeepConnection, answer.Blocks);
                    await connection.SendAsync(WithTime(answer), options.RequestTimeout, linked.Token);
                }
            }
        }
        async Task Heartbeat()
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), linked.Token);
                if (Environment.TickCount64 - Interlocked.Read(ref lastReceived) >= (options.InactivityTimeout - TimeSpan.FromSeconds(20)).TotalMilliseconds)
                    await RequestAsync([], synchronize: true, ct: linked.Token);
            }
        }
        var tasks = options.Online ? new[] { Receive(), Process(), Heartbeat() } : new[] { Receive(), Process() };
        try { await await Task.WhenAny(tasks); }
        finally
        {
            stop.Cancel(); queue.Writer.TryComplete();
            foreach (var request in pending.Values) request.Completion.TrySetException(new IOException("Session closed before reply."));
            await connection.DisposeAsync();
            try { await Task.WhenAll(tasks); } catch { /* The first failure is propagated by WhenAny; cancellation drains the other loops. */ }
            Interlocked.Exchange(ref running, 2);
        }
    }
    public async ValueTask DisposeAsync() { stop.Cancel(); await connection.DisposeAsync(); }
}
