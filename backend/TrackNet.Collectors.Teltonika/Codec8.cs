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
        if (reader.Number(1) != 8) throw new InvalidDataException("Only Codec 8 is supported.");
        var count = (int)reader.Number(1); if (count == 0) throw new InvalidDataException("Empty AVL frame.");
        var records = new GpsRecord[count];
        for (var i = 0; i < count; i++)
        {
            var timestamp = reader.Number(8);
            if (timestamp > 253402300799999UL) throw new InvalidDataException("Invalid timestamp.");
            var time = DateTimeOffset.FromUnixTimeMilliseconds((long)timestamp);
            if (reader.Number(1) > 2) throw new InvalidDataException("Invalid priority.");
            var longitude = unchecked((int)reader.Number(4)) / 10000000m; var latitude = unchecked((int)reader.Number(4)) / 10000000m;
            reader.Number(2); var angle = (int)reader.Number(2); var satellites = (int)reader.Number(1); var speed = (int)reader.Number(2);
            if (latitude is < -90 or > 90 || longitude is < -180 or > 180 || angle > 360) throw new InvalidDataException("Invalid GPS coordinates.");
            reader.Number(1); var total = reader.Number(1); var actual = 0UL;
            foreach (var size in new[] { 1, 2, 4, 8 })
            {
                var entries = reader.Number(1); actual += entries;
                for (ulong n = 0; n < entries; n++) { reader.Number(1); reader.Number(size); }
            }
            if (actual != total) throw new InvalidDataException("Invalid IO count.");
            records[i] = new(time, latitude, longitude, angle, satellites, speed);
        }
        if (reader.Number(1) != (ulong)count || !reader.Done) throw new InvalidDataException("Invalid record count or trailing data.");
        return records;
    }
    private ref struct Reader(ReadOnlySpan<byte> data)
    {
        private ReadOnlySpan<byte> remaining = data;
        public bool Done => remaining.IsEmpty;
        public ulong Number(int size)
        {
            if (remaining.Length < size) throw new InvalidDataException("Truncated AVL record.");
            ulong value = size switch { 1 => remaining[0], 2 => BinaryPrimitives.ReadUInt16BigEndian(remaining), 4 => BinaryPrimitives.ReadUInt32BigEndian(remaining), 8 => BinaryPrimitives.ReadUInt64BigEndian(remaining), _ => throw new InvalidDataException() };
            remaining = remaining[size..]; return value;
        }
    }
}
