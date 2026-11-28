using System.Buffers;
using System.Buffers.Binary;

namespace Vitex.Protocol;

public sealed class PacketCodec
{
    public const byte Header = 0xD8;
    public int MaxBodyLength { get; }
    public BlockRegistry Blocks { get; }
    public PacketCodec(BlockRegistry? blocks = null, int maxBodyLength = 32767)
    {
        if (maxBodyLength is < 4 or > ushort.MaxValue) throw new ArgumentOutOfRangeException(nameof(maxBodyLength));
        Blocks = blocks ?? BlockRegistry.Proto2; MaxBodyLength = maxBodyLength;
    }
    public static ushort Crc(ReadOnlySpan<byte> payload)
    {
        ushort crc = 0xFFFF;
        foreach (var value in payload) { crc ^= value; for (var bit = 0; bit < 8; bit++) crc = (ushort)((crc & 1) != 0 ? (crc >> 1) ^ 0x8408 : crc >> 1); }
        return (ushort)(crc ^ 0xFFFF);
    }
    public Packet Decode(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 3) throw new ProtocolException(ProtocolError.InvalidLength, "Incomplete frame header.");
        if (frame[0] != Header) throw new ProtocolException(ProtocolError.InvalidHeader, "Invalid frame header.");
        var length = BinaryPrimitives.ReadUInt16BigEndian(frame[1..]);
        if (length < 4 || length > MaxBodyLength || frame.Length != length + 3) throw new ProtocolException(ProtocolError.InvalidLength, "Invalid frame length.");
        var payload = frame.Slice(3, length - 2);
        if (Crc(payload) != BinaryPrimitives.ReadUInt16BigEndian(frame[^2..])) throw new ProtocolException(ProtocolError.InvalidCrc, "Invalid frame checksum.");
        if ((payload[1] & 0xF0) != 0) throw new ProtocolException(ProtocolError.InvalidFlags, "Reserved flags are set.");
        var blocks = new List<Block>(); var position = 2;
        while (position < payload.Length)
        {
            var type = payload[position++]; var size = Blocks.Length(type, payload[position..]);
            blocks.Add(new(type, payload.Slice(position, size))); position += size;
        }
        ValidateUpdate(blocks);
        return new(payload[0], (PacketFlags)payload[1], blocks);
    }
    // A partial frame leaves the sequence untouched; invalid data throws rather than silently resynchronizing.
    public bool TryDecode(ref ReadOnlySequence<byte> buffer, out Packet? packet)
    {
        packet = null;
        if (buffer.Length < 3) return false;
        Span<byte> header = stackalloc byte[3]; buffer.Slice(0, 3).CopyTo(header);
        if (header[0] != Header) throw new ProtocolException(ProtocolError.InvalidHeader, "Invalid frame header.");
        var length = BinaryPrimitives.ReadUInt16BigEndian(header[1..]);
        if (length < 4 || length > MaxBodyLength) throw new ProtocolException(ProtocolError.InvalidLength, "Invalid frame length.");
        if (buffer.Length < length + 3) return false;
        packet = Decode(buffer.Slice(0, length + 3).ToArray()); buffer = buffer.Slice(length + 3); return true;
    }
    public byte[] Encode(Packet packet)
    {
        ValidateUpdate(packet.Blocks);
        if (((byte)packet.Flags & 0xF0) != 0) throw new ProtocolException(ProtocolError.InvalidFlags, "Reserved flags are set.");
        var size = 4;
        for (var i = 0; i < packet.Blocks.Count; i++)
        {
            var block = packet.Blocks[i];
            if (Blocks.Length(block.Type, block.Data) != block.Data.Length) throw new ProtocolException(ProtocolError.InvalidBlock, "Wrong block size.");
            if (Blocks.Get(block.Type).Shape == BlockShape.Remainder && i != packet.Blocks.Count - 1) throw new ProtocolException(ProtocolError.InvalidBlock, "A remainder block must be last.");
            size = checked(size + 1 + block.Data.Length);
            if (size > MaxBodyLength) throw new ProtocolException(ProtocolError.InvalidLength, "Frame is too large.");
        }
        var frame = new byte[size + 3]; frame[0] = Header; BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(1), (ushort)size);
        frame[3] = packet.Number; frame[4] = (byte)packet.Flags; var offset = 5;
        foreach (var block in packet.Blocks) { frame[offset++] = block.Type; block.Data.CopyTo(frame.AsSpan(offset)); offset += block.Data.Length; }
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(offset), Crc(frame.AsSpan(3, size - 2))); return frame;
    }
    private static void ValidateUpdate(IEnumerable<Block> blocks)
    {
        var updating = false;
        foreach (var block in blocks)
        {
            if (updating && block.Type is 5 or 6 or 0x24) throw new ProtocolException(ProtocolError.InvalidBlock, "Only value blocks may follow UpdateData.");
            if (block.Type == 6) updating = true;
        }
    }
}
