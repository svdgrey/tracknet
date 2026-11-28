using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using TrackNet.Api.Users;

namespace TrackNet.Api.Vehicles;

// Narrow upload format: browser-cropped, non-interlaced RGB/RGBA PNG, exactly 356x200.
// Validate chunk CRCs and the bounded scanline stream; never trust a MIME label or dimensions alone.
public static class VehiclePhotoCodec
{
    private static readonly byte[] Signature = [137, 80, 78, 71, 13, 10, 26, 10];
    private static ManagementException Invalid() => new(400, "Некоректна фотографія. Оберіть файл і повторіть кадрування.");
    public static byte[] ValidateUpload(string? dataUrl)
    {
        const string prefix = "data:image/png;base64,";
        if (dataUrl is null || !dataUrl.StartsWith(prefix, StringComparison.Ordinal) || dataUrl.Length > 700_000) throw Invalid();
        byte[] bytes;
        try { bytes = Convert.FromBase64String(dataUrl[prefix.Length..]); }
        catch (FormatException) { throw Invalid(); }
        if (bytes.Length is < 57 or > 524288 || !bytes.AsSpan(0, 8).SequenceEqual(Signature)) throw Invalid();
        using var compressed = new MemoryStream();
        var offset = 8; var channels = 0; var ended = false; var dataStarted = false; var dataEnded = false;
        while (offset < bytes.Length)
        {
            if (bytes.Length - offset < 12) throw Invalid();
            var length = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset, 4));
            if (length > bytes.Length - offset - 12) throw Invalid();
            var count = (int)length;
            var type = Encoding.ASCII.GetString(bytes, offset + 4, 4);
            var chunk = bytes.AsSpan(offset + 8, count);
            if (Crc(bytes.AsSpan(offset + 4, count + 4)) != BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset + 8 + count, 4))) throw Invalid();
            if (offset == 8 && type != "IHDR") throw Invalid();
            switch (type)
            {
                case "IHDR":
                    if (offset != 8 || count != 13 || BinaryPrimitives.ReadUInt32BigEndian(chunk) != 356 ||
                        BinaryPrimitives.ReadUInt32BigEndian(chunk[4..]) != 200 || chunk[8] != 8 || chunk[9] is not (2 or 6) ||
                        chunk[10] != 0 || chunk[11] != 0 || chunk[12] != 0) throw Invalid();
                    channels = chunk[9] == 6 ? 4 : 3;
                    break;
                case "IDAT":
                    if (dataEnded) throw Invalid();
                    dataStarted = true; compressed.Write(chunk); break;
                case "IEND":
                    if (count != 0 || !dataStarted || offset + 12 != bytes.Length) throw Invalid();
                    ended = true; break;
                case "sRGB": if (count != 1 || chunk[0] > 3 || dataStarted) throw Invalid(); break;
                case "gAMA": if (count != 4 || dataStarted) throw Invalid(); break;
                case "cHRM": if (count != 32 || dataStarted) throw Invalid(); break;
                case "pHYs": if (count != 9 || dataStarted) throw Invalid(); break;
                default: throw Invalid(); // No animation, EXIF, text, embedded profiles or unknown chunks.
            }
            if (dataStarted && type != "IDAT") dataEnded = true;
            offset += count + 12;
        }
        if (!ended || channels == 0) throw Invalid();
        compressed.Position = 0;
        try
        {
            using var zlib = new ZLibStream(compressed, CompressionMode.Decompress);
            var row = new byte[356 * channels + 1];
            for (var y = 0; y < 200; y++) { zlib.ReadExactly(row); if (row[0] > 4) throw Invalid(); }
            if (zlib.ReadByte() != -1) throw Invalid();
        }
        catch (IOException) { throw Invalid(); }
        catch (InvalidDataException) { throw Invalid(); }
        return bytes;
    }
    private static uint Crc(ReadOnlySpan<byte> bytes)
    {
        var crc = uint.MaxValue;
        foreach (var value in bytes) { crc ^= value; for (var bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xedb88320u); }
        return ~crc;
    }
    public static (byte[] Bytes, string ContentType)? ReadLegacy(byte[] stored)
    {
        if (stored.Length > 8_000_000) return null;
        var text = Encoding.UTF8.GetString(stored);
        string? mime = text.StartsWith("data:image/png;base64,", StringComparison.Ordinal) ? "image/png" :
            text.StartsWith("data:image/jpeg;base64,", StringComparison.Ordinal) ? "image/jpeg" : null;
        if (mime is null) return null;
        try
        {
            var bytes = Convert.FromBase64String(text[(text.IndexOf(',') + 1)..]);
            if (mime == "image/png" && bytes.AsSpan().StartsWith(Signature)) return (bytes, mime);
            if (mime == "image/jpeg" && bytes.Length >= 4 && bytes[0] == 255 && bytes[1] == 216 && bytes[^2] == 255 && bytes[^1] == 217) return (bytes, mime);
        }
        catch (FormatException) { }
        return null;
    }
}
