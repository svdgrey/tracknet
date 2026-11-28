using System.Buffers.Binary;

using TrackNet.Gps;

namespace TrackNet.Collectors.Teltonika;

public static class Codec8
{
    public const int MaxPayload = 65536;
    public static ushort Crc(ReadOnlySpan<byte> bytes)
    {
        ushort crc = 0;
        foreach (var value in bytes) { crc ^= value; for (var i = 0; i < 8; i++) crc = (ushort)((crc & 1) != 0 ? (crc >> 1) ^ 0xA001 : crc >> 1); }
        return crc;
    }
    public static GpsRecord[] Decode(ReadOnlySpan<byte> payload, uint crc)
    {
        if (payload.Length is < 3 or > MaxPayload || crc != Crc(payload)) throw new InvalidDataException("Invalid frame CRC or size.");
        var reader = new Reader(payload);
        var codec = reader.Number(1);
        if (codec is not (8 or 0x8e)) throw new InvalidDataException("Only Codec 8 and Codec 8 Extended are supported.");
        var width = codec == 8 ? 1 : 2;
        var count = (int)reader.Number(1); if (count == 0) throw new InvalidDataException("Empty AVL frame.");
        var records = new GpsRecord[count];
        for (var i = 0; i < count; i++)
        {
            var timestamp = reader.Number(8);
            if (timestamp > 253402300799999UL) throw new InvalidDataException("Invalid timestamp.");
            var time = DateTimeOffset.FromUnixTimeMilliseconds((long)timestamp);
            var priority = (int)reader.Number(1);
            if (priority > 2) throw new InvalidDataException("Invalid priority.");
            var longitude = unchecked((int)reader.Number(4)) / 10000000m; var latitude = unchecked((int)reader.Number(4)) / 10000000m;
            var altitude = (int)reader.Number(2); var angle = (int)reader.Number(2); var satellites = (int)reader.Number(1); var speed = (int)reader.Number(2);
            if (latitude is < -90 or > 90 || longitude is < -180 or > 180 || angle > 360) throw new InvalidDataException("Invalid GPS coordinates.");
            var eventId = (int)reader.Number(width); var total = reader.Number(width);
            var values = new List<GpsIoValue>();
            var ids = new HashSet<int>();
            foreach (var size in new[] { 1, 2, 4, 8 })
            {
                var entries = reader.Number(width);
                if ((ulong)values.Count + entries > total) throw new InvalidDataException("Invalid IO count.");
                for (ulong n = 0; n < entries; n++)
                {
                    var id = (int)reader.Number(width);
                    if (!ids.Add(id)) throw new InvalidDataException("Duplicate IO ID.");
                    values.Add(new(id, reader.Hex(size)));
                }
            }
            if (width == 2)
            {
                var entries = reader.Number(2);
                if ((ulong)values.Count + entries > total) throw new InvalidDataException("Invalid IO count.");
                for (ulong n = 0; n < entries; n++)
                {
                    var id = (int)reader.Number(2); var length = (int)reader.Number(2);
                    if (!ids.Add(id)) throw new InvalidDataException("Duplicate IO ID.");
                    values.Add(new(id, reader.Hex(length)));
                }
            }
            if ((ulong)values.Count != total) throw new InvalidDataException("Invalid IO count.");
            records[i] = new(time, latitude, longitude, angle, satellites, speed, Telemetry: new("teltonika", eventId, priority, altitude, values.AsReadOnly()));
        }
        if (reader.Number(1) != (ulong)count || !reader.Done) throw new InvalidDataException("Invalid record count or trailing data.");
        return records;
    }
    private ref struct Reader(ReadOnlySpan<byte> data)
    {
        private ReadOnlySpan<byte> remaining = data;
        public bool Done => remaining.IsEmpty;
        public string Hex(int size)
        {
            if (remaining.Length < size) throw new InvalidDataException("Truncated IO value.");
            var value = Convert.ToHexString(remaining[..size]); remaining = remaining[size..]; return value;
        }
        public ulong Number(int size)
        {
            if (remaining.Length < size) throw new InvalidDataException("Truncated AVL record.");
            ulong value = size switch { 1 => remaining[0], 2 => BinaryPrimitives.ReadUInt16BigEndian(remaining), 4 => BinaryPrimitives.ReadUInt32BigEndian(remaining), 8 => BinaryPrimitives.ReadUInt64BigEndian(remaining), _ => throw new InvalidDataException() };
            remaining = remaining[size..]; return value;
        }
    }
}
