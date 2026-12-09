using System.Buffers.Binary;
using System.Text;
using Microsoft.Extensions.Logging;
using TrackNet.Collectors.VitexLegacy;
using TrackNet.Gps;
using Xunit;

namespace TrackNet.Api.Tests;

public sealed class LegacyDiagnosticsTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    public async Task StartupFourByteAckAllowsConfigurationRegistrationAndGps(int chunkSize)
    {
        var hello = LegacyPacket.Frame(0, 0, new byte[] { 0, 0, 0, 123, 0, 0, 0, 0 });
        var gps = Convert.FromHexString((string)VitexLegacyTests.Vectors.Last()[0]);
        using var stream = new DeviceStream([..hello, ..VitexLegacyTests.ConfigurationFrame(), ..gps], chunkSize);
        var store = new Store();
        var connections = new CollectorConnections();
        store.BeforeSave = () => Assert.Equal(new[] { 12 }, connections.Snapshot());
        await Assert.ThrowsAsync<EndOfStreamException>(() => new LegacySession(store, connections, new CaptureLogger()).Run(stream, default));
        Assert.Single(store.Records);
        Assert.Equal(LegacyPacket.Frame(1, 0x0c, []).Concat(LegacyPacket.Frame(128, 0, new byte[5])), stream.Sent);
        Assert.Empty(connections.Snapshot());
    }

    [Fact]
    public async Task InvalidGpsReportsDecodedFieldsWithoutStoringOrAcknowledging()
    {
        var original = Convert.FromHexString((string)VitexLegacyTests.Vectors.Last()[0]);
        var payload = original.AsSpan(5, original.Length - 7).ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(4 + 18), 65535);
        var gps = LegacyPacket.Frame(128, 0x12, payload);
        using var stream = new DeviceStream([..VitexLegacyTests.ConfigurationFrame(), ..gps]);
        var store = new Store();
        var logger = new CaptureLogger();
        await Assert.ThrowsAsync<InvalidDataException>(() => new LegacySession(store, new(), logger).Run(stream, default));
        Assert.Empty(store.Records);
        Assert.Empty(stream.Sent);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning
            && e.Text.Contains("direction 65535") && e.Text.Contains("latitude 50.5")
            && e.Text.Contains("server UTC") && e.Text.Contains("version 4"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(4096)]
    public async Task RecoversAfterNoiseBadLengthAndBadCrcWithoutAcknowledgingCorruptGps(int chunkSize)
    {
        var gps = Convert.FromHexString((string)VitexLegacyTests.Vectors.Last()[0]);
        var corrupt = gps.ToArray();
        corrupt[^1] ^= 1;
        // The final D7 in this invalid length is also the start of the next valid frame.
        byte[] input = [0, 1, 2, 0xd7, 0xff, ..VitexLegacyTests.ConfigurationFrame(), ..corrupt, ..gps];
        var logger = new CaptureLogger();
        using var stream = new DeviceStream(input, chunkSize);
        var store = new Store();
        var connections = new CollectorConnections();
        await Assert.ThrowsAsync<EndOfStreamException>(() => new LegacySession(store, connections, logger).Run(stream, default));
        Assert.Single(store.Records);
        Assert.Equal(LegacyPacket.Frame(128, 0, new byte[5]), stream.Sent.ToArray());
        Assert.Equal(2, logger.Entries.Count(e => e.Text.Contains("frame recovered")));
        Assert.Empty(connections.Snapshot());
    }

    [Fact]
    public async Task RetainsSubsequentPacketsWhenDamagedLengthSwallowsSeveralFrames()
    {
        var gps = Convert.FromHexString((string)VitexLegacyTests.Vectors.Last()[0]);
        byte[] inner = [..VitexLegacyTests.ConfigurationFrame(), ..gps, ..gps];
        var corrupt = new byte[3 + inner.Length + 2];
        corrupt[0] = 0xd7;
        BinaryPrimitives.WriteUInt16BigEndian(corrupt.AsSpan(1), (ushort)(corrupt.Length - 3));
        inner.CopyTo(corrupt, 3);
        // Force a wrong outer CRC regardless of fixture contents.
        BinaryPrimitives.WriteUInt16BigEndian(corrupt.AsSpan(corrupt.Length - 2),
            (ushort)(LegacyPacket.Crc(corrupt.AsSpan(3, corrupt.Length - 5)) ^ 1));
        using var stream = new DeviceStream(corrupt);
        var store = new Store();
        await Assert.ThrowsAsync<EndOfStreamException>(() => new LegacySession(store, new(), new CaptureLogger()).Run(stream, default));
        Assert.Equal(2, store.Records.Count);
        var ack = LegacyPacket.Frame(128, 0, new byte[5]);
        Assert.Equal(ack.Concat(ack), stream.Sent);
    }

    [Fact]
    public async Task EndlessNoiseHasABoundedResynchronizationBudget()
    {
        using var stream = new DeviceStream(new byte[4097]);
        var logger = new CaptureLogger();
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => new LegacySession(new Store(), new(), logger).Run(stream, default));
        Assert.Contains("resynchronization limit exceeded", error.Message);
        Assert.Empty(stream.Sent);
    }

    [Theory]
    [InlineData("D70007", "length", "expected 8..512")]
    [InlineData("D70201", "length", "513")]
    public async Task InvalidHeadersExplainTheFailureWithoutAnAck(string hex, string stage, string reason)
    {
        var logger = new CaptureLogger();
        using var stream = new DeviceStream(Convert.FromHexString(hex));
        await Assert.ThrowsAsync<EndOfStreamException>(() => new LegacySession(new Store(), new(), logger).Run(stream, default));
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Text.Contains("rejected at " + stage) && e.Text.Contains(reason));
        Assert.Empty(stream.Sent);
    }

    [Fact]
    public async Task BadCrcIsReportedBeforeAnyPassportFieldsAreParsed()
    {
        var frame = VitexLegacyTests.ConfigurationFrame();
        frame[^1] ^= 1;
        var logger = new CaptureLogger();
        using var stream = new DeviceStream(frame);
        await Assert.ThrowsAsync<EndOfStreamException>(() => new LegacySession(new Store(), new(), logger).Run(stream, default));
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Text.Contains("Invalid legacy CRC: received") && e.Text.Contains("calculated"));
        Assert.DoesNotContain(logger.Entries, e => e.Text.Contains("configuration HW") || e.Text.Contains("registering"));
        Assert.Empty(stream.Sent);
    }

    [Fact]
    public async Task FragmentedConfigurationLogsOnlySafeFieldsAndAckFollowsStorage()
    {
        var frame = VitexLegacyTests.ConfigurationFrame(0x253, "123456789012345");
        // Place recognizable secrets into APN/password areas of the actual configuration.
        var configStart = 3 + 6 + 22 + 1;
        Encoding.ASCII.GetBytes("secret-apn").CopyTo(frame, configStart + 10);
        Encoding.ASCII.GetBytes("secret-pw").CopyTo(frame, configStart + 40);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(frame.Length - 2), LegacyPacket.Crc(frame.AsSpan(3, frame.Length - 5)));
        var gps = Convert.FromHexString((string)VitexLegacyTests.Vectors.Last()[0]);
        var logger = new CaptureLogger();
        using var stream = new DeviceStream([..frame, ..gps], chunkSize: 1);
        var store = new Store {BeforeSave = () => Assert.Empty(stream.Sent)};
        await Assert.ThrowsAsync<EndOfStreamException>(() => new LegacySession(store, new(), logger).Run(stream, default));
        Assert.Single(store.Records);
        Assert.Equal(LegacyPacket.Frame(128, 0, new byte[5]), stream.Sent.ToArray());
        var text = string.Join('\n', logger.Entries.Select(e => e.Text));
        Assert.Contains("receive body, 1/", text);
        Assert.Contains("configuration HW 0x0125, FW 0x0253, version 6", text);
        Assert.Contains("GPS version 4", text);
        Assert.Contains("committed", text);
        Assert.Contains("sent ACK, UID 123, packet 128", text);
        Assert.DoesNotContain("secret-apn", text);
        Assert.DoesNotContain("secret-pw", text);
        Assert.DoesNotContain("123456789012345", text);
        Assert.DoesNotContain(Convert.ToHexString(frame), text);
        Assert.DoesNotContain(logger.Entries, e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task TruncatedFrameShowsTheExactStageAndByteCount()
    {
        var logger = new CaptureLogger();
        using var stream = new DeviceStream(Convert.FromHexString("D700288012"));
        await Assert.ThrowsAsync<EndOfStreamException>(() => new LegacySession(new Store(), new(), logger).Run(stream, default));
        Assert.Contains(logger.Entries, e => e.Text.Contains("peer disconnected at body, received 2/40 bytes"));
        Assert.Empty(stream.Sent);
    }

    [Fact]
    public async Task ConfigurationDecodeFailureReportsUidAndVersion()
    {
        var frame = VitexLegacyTests.ConfigurationFrame();
        frame[13] = 99; // UID + hardware + firmware are followed by configuration version.
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(frame.Length - 2), LegacyPacket.Crc(frame.AsSpan(3, frame.Length - 5)));
        var logger = new CaptureLogger();
        using var stream = new DeviceStream(frame);
        await Assert.ThrowsAsync<InvalidDataException>(() => new LegacySession(new Store(), new(), logger).Run(stream, default));
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Text.Contains("Unsupported configuration version: 99") && e.Text.Contains("UID 123, packet 1"));
        Assert.Empty(stream.Sent);
    }

    [Fact]
    public async Task StalledFrameTimesOutWithProgressEvenWithoutMoreIncomingBytes()
    {
        var logger = new CaptureLogger();
        using var stream = new DeviceStream(Convert.FromHexString("D7002880"), stallAtEnd: true);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new LegacySession(new Store(), new(), logger).Run(stream, deadline.Token));
        Assert.False(deadline.IsCancellationRequested);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Text.Contains("frame timeout at body, received 1/40 bytes"));
        Assert.Empty(stream.Sent);
    }

    [Fact]
    public async Task StorageFailureIncludesStageAndDeviceButNeverAcknowledgesTheGps()
    {
        var logger = new CaptureLogger();
        var gps = Convert.FromHexString((string)VitexLegacyTests.Vectors.Last()[0]);
        using var stream = new DeviceStream([..VitexLegacyTests.ConfigurationFrame(), ..gps]);
        var store = new Store {BeforeSave = () => throw new InvalidDataException("Conflicting GPS timestamp.")};
        await Assert.ThrowsAsync<InvalidDataException>(() => new LegacySession(store, new(), logger).Run(stream, default));
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Text.Contains("failed at save, UID 123, packet 128") && e.Text.Contains("module 12, vehicle 34: Conflicting GPS timestamp."));
        Assert.DoesNotContain(logger.Entries, e => e.Text.Contains("sent ACK"));
        Assert.Empty(stream.Sent);
    }

    [Fact]
    public async Task UnexpectedStorageErrorsDoNotLeakTheirMessage()
    {
        var logger = new CaptureLogger();
        using var stream = new DeviceStream(VitexLegacyTests.ConfigurationFrame());
        var store = new Store {RegistrationError = new InvalidOperationException("Password=must-not-be-logged")};
        await Assert.ThrowsAsync<InvalidOperationException>(() => new LegacySession(store, new(), logger).Run(stream, default));
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Text.Contains("failed at register") && e.Text.Contains("InvalidOperationException"));
        Assert.DoesNotContain(logger.Entries, e => e.Text.Contains("must-not-be-logged"));
    }

    private sealed class Store : IGpsStore
    {
        public List<GpsRecord> Records { get; } = [];
        public Action? BeforeSave { get; set; }
        public Exception? RegistrationError { get; init; }
        public Task<GpsDevice?> Resolve(GpsIdentity identity, CancellationToken ct) => Task.FromResult<GpsDevice?>(new(identity, 12, 34));
        public Task<GpsDevice?> Register(GpsIdentity identity, GpsDeviceDetails details, CancellationToken ct) =>
            RegistrationError == null ? Resolve(identity, ct) : Task.FromException<GpsDevice?>(RegistrationError);
        public Task Save(GpsDevice device, GpsRecord[] records, CancellationToken ct)
        {
            BeforeSave?.Invoke();
            Records.AddRange(records);
            return Task.CompletedTask;
        }
    }

    private sealed class CaptureLogger : ILogger<LegacySession>
    {
        public List<(LogLevel Level, string Text)> Entries { get; } = [];
        public bool IsEnabled(LogLevel level) => true;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((level, formatter(state, exception)));
    }

    private sealed class DeviceStream(byte[] input, int chunkSize = int.MaxValue, bool stallAtEnd = false) : Stream
    {
        private int offset;
        public List<byte> Sent { get; } = [];
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (stallAtEnd && offset == input.Length) await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            var count = Math.Min(Math.Min(buffer.Length, chunkSize), input.Length - offset);
            input.AsMemory(offset, count).CopyTo(buffer);
            offset += count;
            return count;
        }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Sent.AddRange(buffer.ToArray());
            return ValueTask.CompletedTask;
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => input.Length;
        public override long Position { get => offset; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
