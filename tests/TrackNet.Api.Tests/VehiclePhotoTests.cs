using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using TrackNet.Api.Users;
using TrackNet.Api.Vehicles;
using Xunit;

namespace TrackNet.Api.Tests;

public sealed class VehiclePhotoTests
{
    internal static byte[] Png(int width = 356, int height = 200, byte filter = 0, bool corruptStream = false)
    {
        using var result = new MemoryStream();
        result.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        void Chunk(string type, byte[] data)
        {
            var body = Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
            var crc = uint.MaxValue;
            foreach (var b in body) { crc ^= b; for (var bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xedb88320u); }
            var buffer = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(buffer, data.Length); result.Write(buffer);
            result.Write(body); BinaryPrimitives.WriteUInt32BigEndian(buffer, ~crc); result.Write(buffer);
        }
        var header = new byte[13]; BinaryPrimitives.WriteInt32BigEndian(header, width); BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8; header[9] = 6; Chunk("IHDR", header);
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, true))
            for (var y = 0; y < height; y++) { var row = new byte[width * 4 + 1]; row[0] = filter; zlib.Write(row); }
        Chunk("IDAT", corruptStream ? [1, 2, 3, 4] : compressed.ToArray()); Chunk("IEND", []);
        return result.ToArray();
    }
    internal static string Url(byte[] png) => "data:image/png;base64," + Convert.ToBase64String(png);
    [Fact]
    public void ValidatesPixelsDimensionsCrcAndMime()
    {
        var png = Png(); Assert.Equal(png, VehiclePhotoCodec.ValidateUpload(Url(png)));
        Assert.Equal(png, VehiclePhotoCodec.ReadLegacy(Encoding.UTF8.GetBytes(Url(png)))!.Value.Bytes);
        var corrupt = png.ToArray(); corrupt[29] ^= 1;
        foreach (var invalid in new[] { Url(corrupt), Url(Png(355)), Url(Png(filter: 5)), Url(Png(corruptStream: true)),
            "data:image/svg+xml;base64,PHN2Zy8+", "data:image/png;base64,???", Url(new byte[524289]) })
            Assert.Equal(400, Assert.Throws<ManagementException>(() => VehiclePhotoCodec.ValidateUpload(invalid)).Status);
        Assert.Null(VehiclePhotoCodec.ReadLegacy(Encoding.UTF8.GetBytes("data:image/svg+xml;base64,PHN2Zy8+")));
    }
}
