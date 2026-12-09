using System.Buffers.Binary;
using System.Text;
using TrackNet.Gps.Tracing;

namespace TrackNet.Collectors.Teltonika;

public static class TeltonikaTrace
{
    public static PacketInspection Inspect(byte[] wire, bool incoming)
    {
        if (!incoming) return wire.Length == 1
            ? new("Відповідь реєстрації", new { accepted = wire[0] == 1, code = wire[0] })
            : new("ACK позицій", new { acceptedRecords = BinaryPrimitives.ReadUInt32BigEndian(wire) });
        if (wire.Length == 17 && wire[0] == 0 && wire[1] == 15)
            return new("Реєстрація IMEI", new { imei = Encoding.ASCII.GetString(wire, 2, 15) });
        var length = (int)BinaryPrimitives.ReadUInt32BigEndian(wire.AsSpan(4));
        var records = Codec8.Decode(wire.AsSpan(8, length), BinaryPrimitives.ReadUInt32BigEndian(wire.AsSpan(8 + length)));
        return new($"AVL · позицій {records.Length}", new { codec = wire[8], records });
    }
}
