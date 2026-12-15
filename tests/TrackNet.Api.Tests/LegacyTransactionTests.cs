using System.Threading.Channels;
using TrackNet.Collectors.VitexLegacy;
using Xunit;

namespace TrackNet.Api.Tests;

public sealed class LegacyTransactionTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 50)]
    [InlineData(2, 110)]
    [InlineData(5, 290)]
    [InlineData(65535, 3932090)]
    public void SyncLeavesTenSecondsForGsmDelivery(int minutes, int seconds)
    {
        Assert.Equal(seconds, new LegacyConfiguration(0, 0, 0, minutes, 0).SyncAfterIdleSeconds);
        Assert.Equal(seconds, new LegacyConfiguration(255, 60, 300, minutes, 0).SyncAfterIdleSeconds);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(9, 9)]
    [InlineData(10, 10)]
    [InlineData(11, 1)]
    public void SyncPreservesShortTimeouts(int timeout, int expected) =>
        Assert.Equal(expected, LegacyConfiguration.SyncDelaySeconds(timeout));

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    public async Task FourByteAckCompletesOnlyMatchingTransactionAndPreservesDeviceErrors(byte error)
    {
        using var stream = new WriteStream();
        var manager = new LegacyTransactions(stream);
        var pending = manager.SendAndWaitAsync(0x11, ReadOnlyMemory<byte>.Empty, 0, TimeSpan.FromSeconds(3));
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
        var second = manager.SendAndWaitAsync(0x11, ReadOnlyMemory<byte>.Empty, 0, TimeSpan.FromSeconds(3));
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
        var expired = manager.SendAndWaitAsync(0x11, ReadOnlyMemory<byte>.Empty, 0, TimeSpan.FromMilliseconds(50));
        var frame = await stream.Frames.Reader.ReadAsync();
        await Assert.ThrowsAsync<TimeoutException>(() => expired);
        Assert.False(manager.TryComplete(new(frame[3], 0, 123, [0])));
        var pending = manager.SendAndWaitAsync(0x11, ReadOnlyMemory<byte>.Empty, 0, TimeSpan.FromSeconds(3));
        var next = await stream.Frames.Reader.ReadAsync();
        Assert.NotEqual(frame[3], next[3]);
        manager.Disconnect();
        await Assert.ThrowsAsync<IOException>(() => pending);
        await Assert.ThrowsAsync<IOException>(() => manager.SendAndWaitAsync(0x11, ReadOnlyMemory<byte>.Empty, 0, TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public async Task ImmediateReplyDuringWriteIsNotLostAndErrorAckIsNotSuccess()
    {
        using var stream = new WriteStream();
        var manager = new LegacyTransactions(stream);
        stream.OnWrite = frame => manager.TryComplete(new(frame[3], 0, 123, [7]));
        var error = await Assert.ThrowsAsync<LegacyCommandException>(() => manager.SendAndWaitAsync(0x11, ReadOnlyMemory<byte>.Empty, 0, TimeSpan.FromSeconds(3)));
        Assert.Equal(7, error.ErrorCode);
    }

    [Fact]
    public async Task SilentDeviceReceivesPeriodicSyncWithoutPendingReplies()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var stream = new WriteStream();
        var manager = new LegacyTransactions(stream);
        var heartbeat = LegacyHeartbeat.Run(manager, TimeSpan.FromMilliseconds(50), stop.Token);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 4; i++)
        {
            var sync = await stream.Frames.Reader.ReadAsync(stop.Token);
            Assert.Equal(LegacyPacket.Frame(127, 2, []), sync);
            var trace = System.Text.Json.JsonSerializer.SerializeToElement(LegacyTrace.Inspect(sync, false).Fields);
            Assert.Equal(System.Text.Json.JsonValueKind.Null, trace.GetProperty("decodeError").ValueKind);
            Assert.False(manager.Expects(new(sync[3], 0, 123, [0])));
        }
        Assert.True(timer.Elapsed >= TimeSpan.FromMilliseconds(180));
        Assert.False(heartbeat.IsCompleted);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => heartbeat);
    }

    [Fact]
    public async Task OutgoingAcksPostponeSyncUntilServerIsIdle()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var stream = new WriteStream();
        var manager = new LegacyTransactions(stream);
        var heartbeat = LegacyHeartbeat.Run(manager, TimeSpan.FromMilliseconds(300), stop.Token);
        for (var i = 0; i < 6; i++)
        {
            await manager.SendAcknowledgementAsync(new(129, 0x12, 123, []), stop.Token);
            Assert.Equal(0, (await stream.Frames.Reader.ReadAsync(stop.Token))[4]);
            await Task.Delay(80, stop.Token);
            Assert.False(stream.Frames.Reader.TryRead(out _));
        }
        Assert.Equal(2, (await stream.Frames.Reader.ReadAsync(stop.Token))[4]);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => heartbeat);
    }

    [Fact]
    public async Task LateSyncRepliesCannotCompleteCommandsEvenAfterNumberWrap()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var stream = new WriteStream();
        var manager = new LegacyTransactions(stream);
        var reply = LegacyPacket.Decode(LegacyPacket.Frame(127, 7, new byte[] { 26, 12, 9, 10, 20, 30 }).AsSpan(3));
        Assert.Equal(0u, reply.Uid);
        for (int i = 0; i < 130; i++)
        {
            var command = manager.SendAndWaitAsync(12, ReadOnlyMemory<byte>.Empty, 13, TimeSpan.FromSeconds(2), stop.Token);
            var request = await stream.Frames.Reader.ReadAsync(stop.Token);
            Assert.InRange(request[3], (byte)1, (byte)126);
            Assert.False(manager.TryComplete(reply));
            Assert.False(manager.TryComplete(new(127, 0, 123, [7])));
            Assert.False(command.IsCompleted);
            Assert.True(manager.TryComplete(new(request[3], 13, 123, [])));
            await command;
        }
        var malformed = LegacyPacket.Frame(1, 7, new byte[] { 26, 13, 9, 10, 20, 30 });
        Assert.Throws<InvalidDataException>(() => LegacyPacket.Decode(malformed.AsSpan(3)));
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
