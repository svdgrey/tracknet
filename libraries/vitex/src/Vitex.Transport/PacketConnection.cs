using System.Buffers.Binary;
using System.Net.Sockets;
using Vitex.Protocol;

namespace Vitex.Transport;

/// <summary>Bounded frame IO over a duplex stream (TCP, TLS or a test stream). One reader; serialized writers.</summary>
public sealed class PacketConnection(Stream stream, PacketCodec? codec = null, bool leaveOpen = false) : IAsyncDisposable
{
    private readonly PacketCodec codec = codec ?? new();
    private readonly SemaphoreSlim readGate = new(1), writeGate = new(1);
    private readonly CancellationTokenSource stopped = new();
    private int disposed;
    public static async Task<PacketConnection> ConnectTcpAsync(string host, int port, PacketCodec? codec = null, CancellationToken ct = default)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try { await socket.ConnectAsync(host, port, ct); return new(new NetworkStream(socket, ownsSocket: true), codec); }
        catch { socket.Dispose(); throw; }
    }
    public async Task<Packet> ReceiveAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        using var deadline = Deadline(timeout, ct);
        if (!await readGate.WaitAsync(0, ct)) throw new InvalidOperationException("Only one frame reader is allowed.");
        try
        {
            var header = new byte[3]; await stream.ReadExactlyAsync(header, deadline.Token);
            var size = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(1));
            if (header[0] != PacketCodec.Header) throw new ProtocolException(ProtocolError.InvalidHeader, "Invalid frame header.");
            if (size < 4 || size > codec.MaxBodyLength) throw new ProtocolException(ProtocolError.InvalidLength, "Invalid frame length.");
            var frame = new byte[size+3]; header.CopyTo(frame,0); await stream.ReadExactlyAsync(frame.AsMemory(3), deadline.Token);
            return codec.Decode(frame);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && !stopped.IsCancellationRequested) { await DisposeAsync(); throw new TimeoutException("Timed out receiving a complete frame."); }
        catch { await DisposeAsync(); throw; }
        finally { readGate.Release(); }
    }
    public async Task SendAsync(Packet packet, TimeSpan timeout, CancellationToken ct = default)
    {
        var frame = codec.Encode(packet); using var deadline = Deadline(timeout, ct);
        var entered = false;
        try { await writeGate.WaitAsync(deadline.Token); entered = true; await stream.WriteAsync(frame, deadline.Token); await stream.FlushAsync(deadline.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && !stopped.IsCancellationRequested) { if (entered) await DisposeAsync(); throw new TimeoutException("Timed out writing frame."); }
        catch { if (entered) await DisposeAsync(); throw; }
        finally { if (entered) writeGate.Release(); }
    }
    private CancellationTokenSource Deadline(TimeSpan timeout, CancellationToken ct)
    {
        if (timeout <= TimeSpan.Zero || timeout > TimeSpan.FromDays(1)) throw new ArgumentOutOfRangeException(nameof(timeout));
        ObjectDisposedException.ThrowIf(disposed != 0, this);
        var result = CancellationTokenSource.CreateLinkedTokenSource(ct, stopped.Token); result.CancelAfter(timeout); return result;
    }
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        stopped.Cancel(); if (!leaveOpen) await stream.DisposeAsync();
    }
}
