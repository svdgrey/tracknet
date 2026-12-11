using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace TrackNet.Collectors.VitexLegacy;

public sealed class LegacyCommandException(byte number, byte errorCode)
    : IOException($"Legacy command {number} failed with device error {errorCode}.")
{
    public byte Number { get; } = number;
    public byte ErrorCode { get; } = errorCode;
}

/// <summary>
/// One manager per TCP connection. The receive loop validates UID and passes decoded replies
/// to TryComplete. All writes, including unsolicited GPS acknowledgements, use the same gate.
/// </summary>
public sealed class LegacyTransactions(Stream stream, ILogger? logger = null, string connectionId = "standalone")
{
    private readonly ILogger log = logger ?? NullLogger.Instance;
    private readonly object stateLock = new();
    private readonly SemaphoreSlim writeGate = new(1, 1);
    private readonly CancellationTokenSource disconnected = new();
    private readonly Dictionary<byte, Pending> pending = [];
    private readonly HashSet<byte> retired = [];
    private byte nextNumber;
    private bool closed;
    private long lastIncomingPacket = Environment.TickCount64;

    public TimeSpan TimeSinceLastIncomingPacket => TimeSpan.FromMilliseconds(Environment.TickCount64 - Interlocked.Read(ref lastIncomingPacket));
    public void ObserveIncomingPacket(LegacyPacket packet)
    {
        Interlocked.Exchange(ref lastIncomingPacket, Environment.TickCount64);
        lock (stateLock)
        {
            // Called only after a complete frame and its device identity are validated.
            // Any incoming packet proves SYNC liveness. Keep an actual matching reply
            // on the normal path so its error code is still checked by TryComplete.
            var probes = pending.Values.Where(transaction => transaction.Sending && transaction.AcceptIncomingActivity
                && !(transaction.Number == packet.Number && transaction.Accepts(packet.Type))).ToArray();
            foreach (var probe in probes)
            {
                pending.Remove(probe.Number);
                probe.Reply.TrySetResult(packet);
            }
        }
    }

    private sealed class Pending(byte number, byte expectedType, byte? alternativeType)
    {
        public byte Number { get; } = number;
        public byte ExpectedType { get; } = expectedType;
        public bool Accepts(byte type) => type == ExpectedType || type == alternativeType;
        public bool Sending { get; set; }
        public bool AcceptIncomingActivity { get; init; }
        public TaskCompletionSource<LegacyPacket> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public async Task<LegacyPacket> SendAndWaitAsync(byte requestType, ReadOnlyMemory<byte> payload,
        byte expectedType, TimeSpan timeout, CancellationToken ct = default, byte? alternativeType = null,
        bool acceptIncomingActivity = false)
    {
        if (timeout <= TimeSpan.Zero || timeout.TotalMilliseconds > uint.MaxValue - 1)
            throw new ArgumentOutOfRangeException(nameof(timeout));
        if (payload.Length > LegacyPacket.MaxBody - 4) throw new ArgumentOutOfRangeException(nameof(payload));
        ct.ThrowIfCancellationRequested();
        using var deadline = new CancellationTokenSource(timeout);
        var transaction = Reserve(expectedType, alternativeType, acceptIncomingActivity);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token, disconnected.Token);
        using var registration = cancellation.Token.Register(() => Interrupt(transaction, ct, deadline.Token));
        var entered = false;
        try
        {
            await writeGate.WaitAsync(cancellation.Token);
            entered = true;
            lock (stateLock)
            {
                cancellation.Token.ThrowIfCancellationRequested();
                if (closed) throw new IOException("Legacy connection is closed.");
                // Reserve before writing: a response can arrive before WriteAsync finishes.
                transaction.Sending = true;
            }
            await stream.WriteAsync(LegacyPacket.Frame(transaction.Number, requestType, payload.Span), cancellation.Token);
            log.LogDebug("Legacy {ConnectionId}: sent transaction {Number}, request 0x{RequestType:X2}, expected 0x{ExpectedType:X2}, timeout {TimeoutMs}ms",
                connectionId, transaction.Number, requestType, expectedType, timeout.TotalMilliseconds);
        }
        catch (Exception ex)
        {
            // A failed/cancelled write may have sent part of a frame. Never write another frame on it.
            if (ex is OperationCanceledException)
            {
                Interrupt(transaction, ct, deadline.Token);
                if (transaction.Sending) Disconnect();
            }
            else
            {
                Fail(transaction, ex);
                if (transaction.Sending) Disconnect();
            }
            // Even a very fast reply cannot make a failed write successful.
            if (transaction.Reply.Task.IsCompletedSuccessfully) throw;
        }
        finally
        {
            if (entered) writeGate.Release();
        }
        return await transaction.Reply.Task;
    }

    public bool Expects(LegacyPacket packet)
    {
        lock (stateLock)
            return !closed && pending.TryGetValue(packet.Number, out var transaction)
                && transaction.Sending && transaction.Accepts(packet.Type);
    }

    public bool TryComplete(LegacyPacket packet)
    {
        lock (stateLock)
        {
            if (closed || !pending.TryGetValue(packet.Number, out var transaction) || !transaction.Sending)
                return false;
            if (!transaction.Accepts(packet.Type))
            {
                log.LogDebug("Legacy {ConnectionId}: transaction {Number} ignores type 0x{ActualType:X2}; expected 0x{ExpectedType:X2}",
                    connectionId, packet.Number, packet.Type, transaction.ExpectedType);
                return false;
            }
            pending.Remove(packet.Number);
            try
            {
                var error = packet.Type == 0 ? packet.AcknowledgementError() : (byte)0;
                if (error != 0) transaction.Reply.TrySetException(new LegacyCommandException(packet.Number, error));
                else transaction.Reply.TrySetResult(packet);
            }
            catch (InvalidDataException error) { transaction.Reply.TrySetException(error); }
            log.LogDebug("Legacy {ConnectionId}: received transaction reply {Number}, type 0x{Type:X2}", connectionId, packet.Number, packet.Type);
            return true;
        }
    }

    public async Task SendAcknowledgementAsync(LegacyPacket packet, CancellationToken ct = default)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, disconnected.Token);
        await writeGate.WaitAsync(cancellation.Token);
        try
        {
            cancellation.Token.ThrowIfCancellationRequested();
            await stream.WriteAsync(packet.Ack(), cancellation.Token);
        }
        catch
        {
            Disconnect();
            throw;
        }
        finally { writeGate.Release(); }
    }

    public void Disconnect()
    {
        lock (stateLock)
        {
            if (closed) return;
            closed = true;
            foreach (var transaction in pending.Values)
                transaction.Reply.TrySetException(new IOException("Legacy connection disconnected while waiting for a reply."));
            pending.Clear();
        }
        disconnected.Cancel();
        // Do not dispose the gate/token while concurrent send operations are unwinding.
        // These per-connection managed objects are collected after the callers finish.
    }

    private Pending Reserve(byte expectedType, byte? alternativeType, bool acceptIncomingActivity)
    {
        lock (stateLock)
        {
            if (closed) throw new IOException("Legacy connection is closed.");
            for (var attempt = 0; attempt < 127; attempt++)
            {
                nextNumber = (byte)(nextNumber % 127 + 1);
                if (pending.ContainsKey(nextNumber) || retired.Contains(nextNumber)) continue;
                var transaction = new Pending(nextNumber, expectedType, alternativeType)
                {
                    AcceptIncomingActivity = acceptIncomingActivity
                };
                pending.Add(nextNumber, transaction);
                return transaction;
            }
            throw new InvalidOperationException("No free legacy transaction numbers; wait for replies or reconnect.");
        }
    }

    private void Interrupt(Pending transaction, CancellationToken caller, CancellationToken deadline)
    {
        lock (stateLock)
        {
            if (!pending.TryGetValue(transaction.Number, out var current) || current != transaction) return;
            pending.Remove(transaction.Number);
            if (transaction.Sending) retired.Add(transaction.Number);
            if (caller.IsCancellationRequested) transaction.Reply.TrySetCanceled(caller);
            else if (deadline.IsCancellationRequested)
            {
                transaction.Reply.TrySetException(new TimeoutException($"Legacy transaction {transaction.Number} timed out waiting for type 0x{transaction.ExpectedType:X2}."));
                log.LogWarning("Legacy {ConnectionId}: transaction {Number} timed out waiting for type 0x{ExpectedType:X2}",
                    connectionId, transaction.Number, transaction.ExpectedType);
            }
            else transaction.Reply.TrySetException(new IOException("Legacy connection is closed."));
        }
    }

    private void Fail(Pending transaction, Exception error)
    {
        lock (stateLock)
        {
            if (!pending.TryGetValue(transaction.Number, out var current) || current != transaction) return;
            pending.Remove(transaction.Number);
            if (transaction.Sending) retired.Add(transaction.Number);
            transaction.Reply.TrySetException(error);
        }
    }
}
