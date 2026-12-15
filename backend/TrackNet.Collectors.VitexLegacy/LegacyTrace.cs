using System.Buffers.Binary;
using TrackNet.Gps.Tracing;

namespace TrackNet.Collectors.VitexLegacy;

public static class LegacyTrace
{
    public static PacketInspection Inspect(byte[] wire, bool incoming)
    {
        var body = wire.AsSpan(3);
        var number = body[0]; var type = body[1];
        var name = type switch { 0 => "ACK", 2 => "SYNC", 7 => "SYNC ACK", 0x0c => "GET CONFIG", 0x0d => "CONFIG", 0x12 => "GPS", _ => $"0x{type:X2}" };
        object? decoded = null; string? error = null;
        uint? uid = incoming && type != 7 && body.Length >= 8 ? BinaryPrimitives.ReadUInt32BigEndian(body[2..]) : null;
        try
        {
            if (incoming)
            {
                var packet = LegacyPacket.Decode(body);
                decoded = type switch
                {
                    0 => new { errorCode = packet.AcknowledgementError() },
                    0x12 => (object)packet.Position(),
                    0x0d => new { passport = packet.DeviceDetails(), settings = packet.Settings() },
                    7 => Calendar(packet.Payload),
                    _ => null
                };
            }
            else if (type == 0 && body.Length >= 9) decoded = new { errorCode = body[6] };
            else if (type == 2 && body.Length != 4) throw new InvalidDataException("Expected empty Legacy SYNC payload.");
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException)
        {
            error = ex.Message;
            // Keep rejected GPS values visible without relaxing production validation.
            if (incoming && type == 0x12 && body.Length >= 40) decoded = RejectedGps(body[6..^2]);
        }
        return new($"{name} · № {number}", new { number, type, name, uid, decoded, decodeError = error, payloadHex = Convert.ToHexString(body[2..^2]) });
    }
    private static object Calendar(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != 6) throw new InvalidDataException("Expected six calendar bytes.");
        return new { year = 2000 + bytes[0], month = bytes[1], day = bytes[2], hour = bytes[3], minute = bytes[4], second = bytes[5] };
    }
    private static object? RejectedGps(ReadOnlySpan<byte> payload)
    {
        if (payload[0] is not (2 or 3 or 4) || payload.Length != (payload[0] == 4 ? 33 : 32)) return null;
        return new
        {
            validated = false, version = payload[0], state = BinaryPrimitives.ReadUInt16BigEndian(payload[1..]),
            calendarUtc = new { year = 2000 + payload[3], month = payload[4], day = payload[5], hour = payload[6], minute = payload[7], second = payload[8] },
            latitude = Coordinate(payload[9..], payload[0]), longitude = Coordinate(payload[13..], payload[0]),
            speed = payload[17], direction = BinaryPrimitives.ReadUInt16BigEndian(payload[18..]), satellites = payload[20],
            distance = payload[0] == 4 ? (object)Float(payload[21..]) : BinaryPrimitives.ReadUInt16BigEndian(payload[22..])
        };
    }
    private static object Coordinate(ReadOnlySpan<byte> bytes, byte version)
    {
        if (version != 2) return Float(bytes);
        var whole = BinaryPrimitives.ReadUInt16BigEndian(bytes);
        return whole / 100 + (whole % 100 + BinaryPrimitives.ReadUInt16BigEndian(bytes[2..]) / 10000m) / 60m;
    }
    private static object Float(ReadOnlySpan<byte> bytes)
    {
        var value = BinaryPrimitives.ReadSingleBigEndian(bytes);
        return float.IsFinite(value) ? value : value.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}
