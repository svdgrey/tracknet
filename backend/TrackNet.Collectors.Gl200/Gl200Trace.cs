using System.Text;
using TrackNet.Gps.Tracing;

namespace TrackNet.Collectors.Gl200;

public static class Gl200Trace
{
    public static PacketInspection Inspect(byte[] wire, bool incoming)
    {
        var text = Encoding.ASCII.GetString(wire);
        var kind = text.Split(',')[0];
        return new(kind, incoming ? new { text, packet = Gl200Packet.Parse(text) } : (object)new { text, fields = text.TrimEnd('$').Split(',') });
    }
}
