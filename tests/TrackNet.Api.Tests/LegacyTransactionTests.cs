using System.Threading.Channels;
using TrackNet.Collectors.VitexLegacy;
using Xunit;

namespace TrackNet.Api.Tests;

public sealed class LegacyTransactionTests
{
    [Theory]
    [InlineData(1, 6)]
    [InlineData(20, 25)]
    [InlineData(255, 260)]
    public void SyncReplyGetsFiveSecondsOfNetworkGrace(int deviceWait, int expected)
    {
        var settings = new LegacyConfiguration(deviceWait, 60, 300, 5, 100);
        Assert.Equal(TimeSpan.FromSeconds(expected), settings.SyncAnswerTimeout);
        Assert.Equal(deviceWait, settings.TimeWaitSeconds);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    public async Task FourByteAckCompletesOnlyMatchingTransactionAndPreservesDeviceErrors(byte error)
    {
        using var stream = new WriteStream();
        var manager = new LegacyTransactions(stream);
        var pending = manager.SendAndWaitAsync(2, ReadOnlyMemory<byte>.Empty, 0, TimeSpan.FromSeconds(3));
        var frame = await stream.Frames.Reader.ReadAsync();
        byte[] payload = [0, 0, 0, 123, error, 1, 2, 3];
        var wrong = LegacyPacket.Decode(LegacyPacket.Frame(0, 0, payload).AsSpan(3));
        Assert.False(manager.TryComplete(wrong));
        Assert.False(pending.IsCompleted);
        var reply = LegacyPacket.Decode(LegacyPacket.Frame(frame[3], 0, payload).AsSpan(3));
        Assert.True(manager.TryComplete(reply));
        if (error == 0) Assert.Equal(reply, await pending);
        else Assert.Equal(error, (await Assert.ThrowsAsync<LegacyCommandException>(() => pending)).ErrorCode);
    }

    [Fact]
    public async Task RepliesMustMatchNumberAndTypeAndCanArriveOutOfOrder()
    {
        using var stream = new WriteStream();
        var manager = new LegacyTransactions(stream);
        var first = manager.SendAndWaitAsync(12, ReadOnlyMemory<byte>.Empty, 13, TimeSpan.FromSeconds(3));
        var second = manager.SendAndWaitAsync(2, ReadOnlyMemory<byte>.Empty, 0, TimeSpan.FromSeconds(3));
        var a = await stream.Frames.Reader.ReadAsync();
        var b = await stream.Frames.Reader.ReadAsync();
        Assert.False(manager.TryComplete(new(a[3], 0, 123, [0])));
        Assert.False(manager.TryComplete(new(127, 13, 123, [])));
        Assert.True(manager.TryComplete(new(b[3], 0, 123, [0])));
        await second;
        Assert.False(first.IsCompleted);
        Assert.True(manager.TryComplete(new(a[3], 13, 123, [])));
        await first;
    }

    [Fact]
    public async Task TimeoutRetiresNumberAndDisconnectCancelsEveryWaiter()
    {
        using var stream = new WriteStream();
        var manager = new LegacyTransactions(stream);
        var expired = manager.SendAndWaitAsync(2, ReadOnlyMemory<byte>.Empty, 0, TimeSpan.FromMilliseconds(50));
        var frame = await stream.Frames.Reader.ReadAsync();
        await Assert.ThrowsAsync<TimeoutException>(() => expired);
        Assert.False(manager.TryComplete(new(frame[3], 0, 123, [0])));
        var pending = manager.SendAndWaitAsync(2, ReadOnlyMemory<byte>.Empty, 0, TimeSpan.FromSeconds(3));
        var next = await stream.Frames.Reader.ReadAsync();
        Assert.NotEqual(frame[3], next[3]);
        manager.Disconnect();
        await Assert.ThrowsAsync<IOException>(() => pending);
        await Assert.ThrowsAsync<IOException>(() => manager.SendAndWaitAsync(2, ReadOnlyMemory<byte>.Empty, 0, TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public async Task ImmediateReplyDuringWriteIsNotLostAndErrorAckIsNotSuccess()
    {
        using var stream = new WriteStream();
        var manager = new LegacyTransactions(stream);
        stream.OnWrite = frame => manager.TryComplete(new(frame[3], 0, 123, [7]));
        var error = await Assert.ThrowsAsync<LegacyCommandException>(() => manager.SendAndWaitAsync(2, ReadOnlyMemory<byte>.Empty, 0, TimeSpan.FromSeconds(3)));
        Assert.Equal(7, error.ErrorCode);
    }

    [Fact]
    public async Task IncomingPacketsConfirmLivenessWithoutCompletingOrExtendingCommands()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        using var stream = new WriteStream();
        var manager = new LegacyTransactions(stream);
        var heartbeat = LegacyHeartbeat.Run(manager, TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(800), deadline.Token);
        var sync = await stream.Frames.Reader.ReadAsync(deadline.Token);
        Assert.Equal(2, sync[4]);
        var command = manager.SendAndWaitAsync(12, ReadOnlyMemory<byte>.Empty, 13, TimeSpan.FromMilliseconds(800), deadline.Token);
        await stream.Frames.Reader.ReadAsync(deadline.Token);
        for (var i = 0; i < 12; i++)
        {
            await Task.Delay(100, deadline.Token);
            manager.ObserveIncomingPacket(new(129, 0x12, 123, []));
            Assert.False(heartbeat.IsCompleted);
            Assert.False(stream.Frames.Reader.TryRead(out _));
        }
        Assert.False(manager.TryComplete(new(sync[3], 0x12, 123, [])));
        Assert.False(manager.TryComplete(new((byte)(sync[3] + 1), 0, 123, [0])));
        await Assert.ThrowsAsync<TimeoutException>(() => command);
        // Once input stops, a NEW probe is sent after the full receive-idle interval.
        var nextSync = await stream.Frames.Reader.ReadAsync(deadline.Token);
        Assert.Equal(2, nextSync[4]);
        Assert.NotEqual(sync[3], nextSync[3]);
        await Assert.ThrowsAsync<TimeoutException>(() => heartbeat);
    }

    [Fact]
    public async Task OutgoingAcknowledgementsDoNotRenewSyncAnswerTimeout()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        using var stream = new WriteStream();
        var manager = new LegacyTransactions(stream);
        var heartbeat = LegacyHeartbeat.Run(manager, TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(400), stop.Token);
        await stream.Frames.Reader.ReadAsync(stop.Token);
        var started = System.Diagnostics.Stopwatch.StartNew();
        while (!heartbeat.IsCompleted)
        {
            await manager.SendAcknowledgementAsync(new(129, 0x12, 123, []), stop.Token);
            await Task.Delay(50, stop.Token);
        }
        await Assert.ThrowsAsync<TimeoutException>(() => heartbeat);
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task OutgoingTrafficDoesNotPostponeTheNextSync()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        using var stream = new WriteStream();
        var manager = new LegacyTransactions(stream);
        manager.ObserveIncomingPacket(new(129, 0x12, 123, []));
        var heartbeat = LegacyHeartbeat.Run(manager, TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(2), stop.Token);
        byte[]? sync = null;
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        while (sync == null && elapsed.Elapsed < TimeSpan.FromSeconds(1))
        {
            await manager.SendAcknowledgementAsync(new(129, 0x12, 123, []), stop.Token);
            await Task.Delay(50, stop.Token);
            while (stream.Frames.Reader.TryRead(out var frame))
                if (frame[4] == 2) sync = frame;
        }
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => heartbeat);
        Assert.NotNull(sync);
        Assert.True(elapsed.Elapsed >= TimeSpan.FromMilliseconds(200));
    }

    [Fact]
    public async Task SyncAckWithCalendarCompletesOnlyTheSyncRequest()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        using var stream = new WriteStream();
        var manager = new LegacyTransactions(stream);
        var heartbeat = LegacyHeartbeat.Run(manager, TimeSpan.FromMilliseconds(20), TimeSpan.FromSeconds(1), stop.Token);
        var sync = await stream.Frames.Reader.ReadAsync(stop.Token);
        var reply = LegacyPacket.Decode(LegacyPacket.Frame(sync[3], 7, new byte[] { 26, 12, 9, 10, 20, 30 }).AsSpan(3));
        Assert.Equal(0u, reply.Uid);
        manager.ObserveIncomingPacket(reply);
        Assert.True(manager.TryComplete(reply));
        await stream.Frames.Reader.ReadAsync(stop.Token); // A new Sync proves the previous one completed.
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => heartbeat);
        var malformed = LegacyPacket.Frame(1, 7, new byte[] { 26, 13, 9, 10, 20, 30 });
        Assert.Throws<InvalidDataException>(() => LegacyPacket.Decode(malformed.AsSpan(3)));
    }

    [Fact]
    public async Task IncomingTrafficPostponesSyncUntilIdle()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        using var stream = new WriteStream();
        var manager = new LegacyTransactions(stream);
        var heartbeat = LegacyHeartbeat.Run(manager, TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(1), stop.Token);
        for (var i = 0; i < 6; i++)
        {
            manager.ObserveIncomingPacket(new(129, 0x12, 123, []));
            await Task.Delay(50, stop.Token);
            Assert.False(stream.Frames.Reader.TryRead(out _));
        }
        var sync = await stream.Frames.Reader.ReadAsync(stop.Token);
        Assert.Equal(2, sync[4]);
        manager.ObserveIncomingPacket(new(sync[3], 0, 123, [0]));
        manager.TryComplete(new(sync[3], 0, 123, [0]));
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => heartbeat);
    }

    [Fact]
    public async Task HeartbeatContinuesAfterMatchingAnswerAndStopsOnCancellation()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        using var stream = new WriteStream();
        var manager = new LegacyTransactions(stream);
        var heartbeat = LegacyHeartbeat.Run(manager, TimeSpan.FromMilliseconds(25), TimeSpan.FromSeconds(1), deadline.Token);
        for (var i = 0; i < 3; i++)
        {
            var sync = await stream.Frames.Reader.ReadAsync(deadline.Token);
            manager.ObserveIncomingPacket(new(sync[3], 0, 123, [0]));
            Assert.True(manager.TryComplete(new(sync[3], 0, 123, [0])));
        }
        await deadline.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => heartbeat);
    }

    internal sealed class WriteStream : Stream
    {
        public Channel<byte[]> Frames { get; } = Channel.CreateUnbounded<byte[]>();
        public Action<byte[]>? OnWrite { get; set; }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var frame = buffer.ToArray();
            Frames.Writer.TryWrite(frame);
            OnWrite?.Invoke(frame);
            return ValueTask.CompletedTask;
        }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
