using TrackNet.Gps.Tracing;
using Vitex.Protocol;

namespace TrackNet.Collectors.VitexProto2;

public static class Proto2Trace
{
    public static PacketInspection Inspect(byte[] bytes, bool incoming)
    {
        var packet = new PacketCodec().Decode(bytes);
        var blocks = packet.Blocks.Select(block =>
        {
            object? value = null; string? error = null;
            try
            {
                value = block.Type switch
                {
                    1 => Blocks.ReadRegistration(block), 2 => Blocks.ReadAuthorization(block).ToString(),
                    7 => Blocks.ReadTimeouts(block), 8 => Blocks.ReadTime(block),
                    0x25 => Blocks.ReadNavigation(block), 0x29 => block.UInt16(),
                    3 or 4 => Blocks.ReadDigits(block), 0x24 => Blocks.ReadErrors(block), 5 => Blocks.ReadQuery(block),
                    0x0e => Blocks.ReadOperator(block),
                    _ => null
                };
            }
            catch (Exception ex) when (ex is IOException or ArgumentException) { error = ex.Message; }
            return new { type = block.Type, name = ((BlockType)block.Type).ToString(), rawHex = Convert.ToHexString(block.Data), value, error };
        }).ToArray();
        return new($"Proto2 {packet.Flags} · № {packet.Number} · блоків {blocks.Length}", new { packet.Number, flags = packet.Flags.ToString(), blocks });
    }
}
