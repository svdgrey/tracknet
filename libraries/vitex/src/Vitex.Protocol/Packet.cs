using System.Buffers.Binary;

namespace Vitex.Protocol;

[Flags]
public enum PacketFlags : byte { None = 0, KeepConnection = 1, WaitAnswer = 2, Answer = 4, Synchronize = 8 }
public sealed class Packet(byte number, PacketFlags flags, IEnumerable<Block> blocks)
{
    public byte Number { get; } = number;
    public PacketFlags Flags { get; } = flags;
    public IReadOnlyList<Block> Blocks { get; } = Array.AsReadOnly(blocks.ToArray());
    public Packet Reply(IEnumerable<Block> blocks) => new(Number, PacketFlags.Answer | (Flags & PacketFlags.Synchronize), blocks);
}

// Owned bytes keep wire representation intact, including block types with no application-specific model.
public sealed class Block(byte type, ReadOnlySpan<byte> data)
{
    private readonly byte[] bytes = data.ToArray();
    public byte Type { get; } = type;
    public ReadOnlySpan<byte> Data => bytes;
    public byte Byte(int offset = 0) => bytes[offset];
    public ushort UInt16(int offset = 0) => BinaryPrimitives.ReadUInt16BigEndian(Data[offset..]);
    public uint UInt32(int offset = 0) => BinaryPrimitives.ReadUInt32BigEndian(Data[offset..]);
    public static Block Scalar(byte type, byte value) => new(type, [value]);
    public static Block Word(byte type, ushort value) { Span<byte> data = stackalloc byte[2]; BinaryPrimitives.WriteUInt16BigEndian(data, value); return new(type, data); }
    public static Block DWord(byte type, uint value) { Span<byte> data = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(data, value); return new(type, data); }
    public static Block PeripheralDWord(byte type, byte peripheral, uint value) { Span<byte> data = stackalloc byte[5]; data[0] = peripheral; BinaryPrimitives.WriteUInt32BigEndian(data[1..], value); return new(type, data); }
}

public enum ProtocolError { InvalidHeader, InvalidLength, InvalidCrc, InvalidFlags, UnknownBlock, TruncatedBlock, InvalidBlock }
public sealed class ProtocolException(ProtocolError error, string message) : IOException(message)
{
    public ProtocolError Error { get; } = error;
}
