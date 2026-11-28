namespace Vitex.Protocol;

public enum BlockShape { Fixed, ByteLengthPrefixed, Remainder }
public sealed record BlockLayout(byte Type, BlockShape Shape, int Size = 0, bool HasAddress = false);
public sealed class BlockRegistry
{
    private readonly IReadOnlyDictionary<byte, BlockLayout> layouts;
    public BlockRegistry(IEnumerable<BlockLayout> definitions)
    {
        var items = definitions.ToArray();
        if (items.Any(d => d.Size < 0 || d.Size > 65530 || !Enum.IsDefined(d.Shape))) throw new ArgumentException("Invalid block layout.", nameof(definitions));
        layouts = items.ToDictionary(d => d.Type);
    }
    public IReadOnlyCollection<BlockLayout> Layouts => layouts.Values.ToArray();
    public BlockLayout Get(byte type) => layouts.TryGetValue(type, out var layout) ? layout : throw new ProtocolException(ProtocolError.UnknownBlock, $"Unknown block 0x{type:X2}; its size cannot be inferred.");
    public int Length(byte type, ReadOnlySpan<byte> remaining)
    {
        var layout = Get(type);
        var length = layout.Shape switch
        {
            BlockShape.Fixed => layout.Size,
            BlockShape.ByteLengthPrefixed => remaining.IsEmpty ? throw new ProtocolException(ProtocolError.TruncatedBlock, "Missing string length.") : 1 + remaining[0],
            BlockShape.Remainder => remaining.Length,
            _ => throw new ProtocolException(ProtocolError.InvalidBlock, "Unknown block shape.")
        };
        if (remaining.Length < length) throw new ProtocolException(ProtocolError.TruncatedBlock, $"Truncated block 0x{type:X2}.");
        if (type is 0x05 or 0x24)
        {
            var offset = 0;
            while (offset < length)
            {
                var referenced = Get(remaining[offset++]);
                if (referenced.Type is 0x05 or 0x06 or 0x24) throw new ProtocolException(ProtocolError.InvalidBlock, "Nested control list is invalid.");
                offset += (referenced.HasAddress ? 1 : 0) + (type == 0x24 ? 1 : 0);
                if (offset > length) throw new ProtocolException(ProtocolError.TruncatedBlock, "Incomplete query/error entry.");
                if (type == 0x24 && remaining[offset - 1] is not (1 or 2)) throw new ProtocolException(ProtocolError.InvalidBlock, "Unknown operation error.");
            }
        }
        return length;
    }
    public static BlockRegistry Proto2 { get; } = Create();
    private static BlockRegistry Create()
    {
        var definitions = new List<BlockLayout>();
        void Fixed(int size, params byte[] types) { definitions.AddRange(types.Select(t => new BlockLayout(t, BlockShape.Fixed, size))); }
        Fixed(10, 0x01, 0x04); Fixed(8, 0x03); Fixed(4, 0x07, 0x08, 0x2A);
        Fixed(1, 0x02, 0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0F, 0x10, 0x11, 0x1B, 0x1C, 0x26);
        Fixed(2, 0x12, 0x13, 0x14, 0x16, 0x1A, 0x27, 0x28, 0x29);
        Fixed(3, 0x18, 0x19); Fixed(5, 0x15, 0x17, 0x20); Fixed(6, 0x21, 0x22); Fixed(7, 0x23); Fixed(14, 0x25);
        Fixed(0, 0x06, 0x1D, 0x1E, 0x1F, 0x2B);
        definitions.Add(new(0x0E, BlockShape.ByteLengthPrefixed));
        definitions.AddRange(new byte[] { 0x05, 0x24 }.Select(t => new BlockLayout(t, BlockShape.Remainder)));
        return new(definitions.Select(d => d with { HasAddress = d.Type is >= 0x12 and <= 0x1A or 0x20 or 0x27 or 0x28 }));
    }
}
