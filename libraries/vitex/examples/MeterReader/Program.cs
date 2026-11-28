using Vitex.Protocol;

// No GPS, database, hosting framework or network required.
var codec = new PacketCodec();
var packet = new Packet(1, PacketFlags.WaitAnswer,
    [Blocks.Time(DateTimeOffset.UtcNow), Block.PeripheralDWord((byte)BlockType.MeterVolumeReadingsLitres, 2, 12345)]);
var bytes = codec.Encode(packet);
var decoded = codec.Decode(bytes);
var reading = decoded.Blocks.Single(b => b.Type == (byte)BlockType.MeterVolumeReadingsLitres);
Console.WriteLine($"Meter {reading.Byte()}: {reading.UInt32(1)} litres");
Console.WriteLine(Convert.ToHexString(bytes));
