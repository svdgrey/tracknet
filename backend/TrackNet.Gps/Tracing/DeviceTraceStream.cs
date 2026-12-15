using System.Buffers.Binary;

namespace TrackNet.Gps.Tracing;

/// <summary>Observes actual reads/writes, reconstructing protocol frames independently of TCP chunks.</summary>
public sealed class DeviceTraceStream : Stream
{
    private readonly Stream inner;
    private readonly TraceFramer rx;
    private readonly TraceFramer tx;
    private readonly DeviceTraceContext context;
    public DeviceTraceStream(Stream inner, TraceWireFormat format, DeviceTraceContext context)
    {
        this.inner = inner;
        this.context = context;
        rx = new(format, true, (bytes, error) => context.Packet(bytes, true, error));
        tx = new(format, false, (bytes, error) => context.Packet(bytes, false, error));
    }
    public void Finish() { rx.Finish(); tx.Finish(); }
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    { var count = await inner.ReadAsync(buffer, ct); rx.Add(buffer.Span[..count]); return count; }
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
    {
        try { await inner.WriteAsync(buffer, ct); }
        catch (Exception ex) { WriteFailed(buffer.Span, ex); throw; }
        tx.Add(buffer.Span);
    }
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => WriteAsync(buffer.AsMemory(offset, count), ct).AsTask();
    public override int Read(byte[] buffer, int offset, int count) { var read = inner.Read(buffer, offset, count); rx.Add(buffer.AsSpan(offset, read)); return read; }
    public override void Write(byte[] buffer, int offset, int count)
    {
        try { inner.Write(buffer, offset, count); }
        catch (Exception ex) { WriteFailed(buffer.AsSpan(offset, count), ex); throw; }
        tx.Add(buffer.AsSpan(offset, count));
    }
    private void WriteFailed(ReadOnlySpan<byte> bytes, Exception error) => context.Note("Помилка відправлення в сокет", new
    {
        byteCount = bytes.Length, rawHex = Convert.ToHexString(bytes[..Math.Min(bytes.Length, 65548)]),
        truncated = bytes.Length > 65548, error = error.Message, transport = "write-failed-delivery-unknown"
    });
    public override void Flush() => inner.Flush();
    public override Task FlushAsync(CancellationToken ct) => inner.FlushAsync(ct);
    public override bool CanRead => inner.CanRead;
    public override bool CanWrite => inner.CanWrite;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    // Ownership stays with TcpCollector. SDKs may dispose their stream before the final trace event.
}

public sealed class TraceFramer(TraceWireFormat format, bool incoming, Action<byte[], string?> emit)
{
    private readonly byte[] buffer = new byte[65548];
    private int count;
    private bool first = true;
    public void Add(ReadOnlySpan<byte> bytes)
    {
        while (!bytes.IsEmpty)
        {
            var take = Math.Min(bytes.Length, buffer.Length - count);
            bytes[..take].CopyTo(buffer.AsSpan(count)); count += take; bytes = bytes[take..];
            Drain();
            if (count == buffer.Length) { Emit(count, "Frame exceeds trace framing limit."); }
        }
    }
    public void Finish() { if (count > 0) Emit(count, "Incomplete frame at disconnect."); }
    private void Drain()
    {
        while (count > 0)
        {
            int length;
            if (format == TraceWireFormat.ITrackA1)
            {
                if (incoming && count < 16) return;
                length = incoming ? 16 + BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(14)) : 6;
                if (incoming && length is not (22 or 62)) { Emit(count, "Invalid A1 length."); return; }
                if (count < length) return;
                Emit(length, null);
                continue;
            }
            if (format == TraceWireFormat.Gl200)
            {
                if (buffer[0] is 10 or 13) { Consume(1); continue; }
                var end = Array.IndexOf(buffer, (byte)'$', 0, count);
                if (end < 0) return;
                Emit(end + 1, null); continue;
            }
            if (format == TraceWireFormat.Teltonika)
            {
                if (!incoming) length = first ? 1 : 4;
                else if (first)
                {
                    if (count < 2) return;
                    length = 2 + BinaryPrimitives.ReadUInt16BigEndian(buffer);
                    if (length != 17) { Emit(count, "Invalid IMEI frame length."); return; }
                }
                else
                {
                    if (count < 8) return;
                    var payload = BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(4));
                    if (BinaryPrimitives.ReadUInt32BigEndian(buffer) != 0 || payload is < 3 or > 65536)
                    { Emit(count, "Invalid AVL frame header."); return; }
                    length = (int)payload + 12;
                }
                if (count < length) return;
                Emit(length, null); first = false; continue;
            }
            var marker = format == TraceWireFormat.Proto2 ? (byte)0xd8 : (byte)0xd7;
            if (buffer[0] != marker)
            {
                var next = Array.IndexOf(buffer, marker, 0, count);
                Emit(next < 0 ? count : next, "Bytes outside a protocol frame."); continue;
            }
            if (count < 3) return;
            var body = BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(1));
            if (format == TraceWireFormat.AutomateSpecification) body -= 2;
            var max = format == TraceWireFormat.Legacy ? 512 : format == TraceWireFormat.Proto2 ? 32767 : 65533;
            if (body < 4 || body > max) { Emit(1, "Invalid frame length."); continue; }
            length = body + 3;
            if (count < length) return;
            var validCrc = Crc(buffer.AsSpan(3, body - 2)) == BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(length - 2));
            if (!validCrc)
            {
                emit(buffer.AsSpan(0, length).ToArray(), "CRC mismatch; looking for next frame.");
                Consume(1); continue;
            }
            Emit(length, null);
        }
    }
    private void Emit(int length, string? error) { emit(buffer.AsSpan(0, length).ToArray(), error); Consume(length); }
    private void Consume(int length) { buffer.AsSpan(length, count - length).CopyTo(buffer); count -= length; }
    private static ushort Crc(ReadOnlySpan<byte> bytes)
    {
        ushort crc = 0xffff;
        foreach (var b in bytes) { crc ^= b; for (var i = 0; i < 8; i++) crc = (ushort)((crc >> 1) ^ ((crc & 1) != 0 ? 0x8408 : 0)); }
        return (ushort)(crc ^ 0xffff);
    }
}
