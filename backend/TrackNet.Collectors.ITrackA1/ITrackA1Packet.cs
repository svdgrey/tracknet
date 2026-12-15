using System.Globalization;
using TrackNet.Gps;
using TrackNet.Gps.Tracing;
using static System.Buffers.Binary.BinaryPrimitives;

namespace TrackNet.Collectors.ITrackA1;

// IntelliTrac A1 2.1.4 Rev02, binary reports and heartbeat (pp. 9–12).
public sealed record ITrackA1Packet(ushort Transaction, string ModemId, ushort Event, GpsRecord? Position, uint Odometer)
{
    public static int FrameSize(ReadOnlySpan<byte> header)
    {
        if (header.Length < 16 || header[2] != 0 || header[3] != 2)
            throw new InvalidDataException("Expected an asynchronous binary A1 packet.");
        int size = ReadUInt16BigEndian(header[12..]) == 0xab ? 6 : 46;
        if (ReadUInt16BigEndian(header[14..]) != size)
            throw new InvalidDataException("Invalid A1 payload length.");
        return 16 + size;
    }

    public static ITrackA1Packet Parse(ReadOnlySpan<byte> b)
    {
        if (FrameSize(b) != b.Length) throw new InvalidDataException("Incomplete A1 frame.");
        var transaction = ReadUInt16BigEndian(b);
        ulong id = ReadUInt64BigEndian(b[4..]);
        if (id == 0) throw new InvalidDataException("Missing A1 modem ID.");
        string modem = id.ToString(CultureInfo.InvariantCulture);
        ushort kind = ReadUInt16BigEndian(b[12..]);
        if (kind == 0xab) return new(transaction, modem, kind, null, 0);

        DateTimeOffset time;
        if (b[19] > 99) throw new InvalidDataException("Invalid GPS year.");
        try { time = new(2000 + b[19], b[20], b[21], b[16], b[17], b[18], TimeSpan.Zero); }
        catch (ArgumentOutOfRangeException ex) { throw new InvalidDataException("Invalid GPS timestamp.", ex); }

        int altitude = ((sbyte)b[30] << 16) | (b[31] << 8) | b[32];
        var telemetry = new GpsTelemetry("itrack-a1", kind, 0, altitude,
        [
            Raw(b, 37, 4), Raw(b, 41, 1), Raw(b, 43, 2), Raw(b, 45, 1),
            // RTC and send time may change on retries and are not part of the GPS fix.
            Raw(b, 46, 2), Raw(b, 48, 2)
        ]);
        ushort state = (ushort)((b[45] & 2) != 0 ? 8192 : 0);
        var position = new GpsRecord(time, ReadInt32BigEndian(b[22..]) / 100000m,
            ReadInt32BigEndian(b[26..]) / 100000m, ReadUInt16BigEndian(b[35..]) / 10,
            b[42], ReadUInt16BigEndian(b[33..]) * 36 / 100, 0, telemetry,
            new GpsLegacyInputs(state, 0, b[44], b[43], 0, 0, 0));
        return new(transaction, modem, kind, position, ReadUInt32BigEndian(b[37..]));
    }

    private static GpsIoValue Raw(ReadOnlySpan<byte> b, int offset, int length) =>
        new(offset, Convert.ToHexString(b.Slice(offset, length)));

    public byte[] Ack() => [(byte)(Transaction >> 8), (byte)Transaction, 0, 3, 0, 0];
}

public static class ITrackA1Trace
{
    public static PacketInspection Inspect(byte[] wire, bool incoming)
    {
        if (!incoming) return new("ACK", new { transaction = ReadUInt16BigEndian(wire) });
        var packet = ITrackA1Packet.Parse(wire);
        return new(packet.Position == null ? "Heartbeat" : "Position", packet);
    }
}
