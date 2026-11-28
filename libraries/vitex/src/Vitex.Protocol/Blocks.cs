using System.Buffers.Binary;
using System.Text;

namespace Vitex.Protocol;

public static class Blocks
{
    public static Block Registration(Registration value)
    {
        if (((byte)value.Behavior & 0xFC) != 0) throw new ArgumentException("Reserved behavior flags.", nameof(value));
        Span<byte> bytes = stackalloc byte[10]; BinaryPrimitives.WriteUInt32BigEndian(bytes, value.Uid); bytes[4] = value.DeviceModel;
        BinaryPrimitives.WriteUInt16BigEndian(bytes[5..], value.HardwareVersion); BinaryPrimitives.WriteUInt16BigEndian(bytes[7..], value.FirmwareVersion); bytes[9] = (byte)value.Behavior; return new(1, bytes);
    }
    public static Registration ReadRegistration(Block block) { Require(block, 1, 10); if ((block.Byte(9) & 0xFC) != 0) throw Invalid(); return new(block.UInt32(), block.Byte(4), block.UInt16(5), block.UInt16(7), (BehaviorFlags)block.Byte(9)); }
    public static Block Authorization(AuthorizationResult result) => Enum.IsDefined(result) ? Block.Scalar(2, (byte)result) : throw Invalid();
    public static AuthorizationResult ReadAuthorization(Block block) { Require(block, 2, 1); return block.Byte() <= 4 ? (AuthorizationResult)block.Byte() : throw Invalid(); }
    public static Block Time(DateTimeOffset value) { var seconds = value.ToUnixTimeSeconds(); if (seconds is < 0 or > uint.MaxValue) throw new ArgumentOutOfRangeException(nameof(value)); return Block.DWord(8, (uint)seconds); }
    public static DateTimeOffset ReadTime(Block block) { Require(block, 8, 4); return DateTimeOffset.FromUnixTimeSeconds(block.UInt32()); }
    public static Block Timeouts(Timeouts value)
    {
        if (value.RequestSeconds == 0 || value.InactivitySeconds <= 20) throw new ArgumentOutOfRangeException(nameof(value));
        Span<byte> bytes = stackalloc byte[4]; BinaryPrimitives.WriteUInt16BigEndian(bytes, value.RequestSeconds); BinaryPrimitives.WriteUInt16BigEndian(bytes[2..], value.InactivitySeconds); return new(7, bytes);
    }
    public static Timeouts ReadTimeouts(Block block) { Require(block, 7, 4); var value = new Timeouts(block.UInt16(), block.UInt16(2)); _ = Timeouts(value); return value; }
    public static Block Digits(BlockType type, string digits)
    {
        var length = type switch { BlockType.Imei => 15, BlockType.Iccid => 19, _ => throw new ArgumentException("Expected IMEI or ICCID.") };
        if (digits.Length != length || digits.Any(c => c is < '0' or > '9')) throw new ArgumentException("Invalid BCD digits.", nameof(digits));
        var bytes = new byte[(length+1)/2]; for (var i=0;i<bytes.Length;i++) bytes[i] = (byte)(((digits[i*2]-'0')<<4) | (i*2+1 < length ? digits[i*2+1]-'0' : 15)); return new((byte)type, bytes);
    }
    public static string ReadDigits(Block block)
    {
        var count = block.Type switch { 3 => 8, 4 => 10, _ => throw Invalid() }; Require(block, block.Type, count);
        var text = new StringBuilder(); for(var i=0;i<count;i++) { var high=block.Byte(i)>>4; var low=block.Byte(i)&15; if(high>9 || (i==count-1 ? low!=15 : low>9)) throw Invalid(); text.Append((char)('0'+high)); if(i<count-1) text.Append((char)('0'+low)); } return text.ToString();
    }
    // The specification gives one byte per character, but no code page. Latin-1 preserves all byte values;
    // callers may explicitly supply their device's single-byte encoding.
    public static Block Operator(string value, Encoding? encoding = null)
    {
        encoding ??= Encoding.Latin1;
        if (!encoding.IsSingleByte) throw new ArgumentException("A single-byte encoding is required.", nameof(encoding));
        var strict = (Encoding)encoding.Clone(); strict.EncoderFallback = EncoderFallback.ExceptionFallback;
        var bytes = strict.GetBytes(value); if (bytes.Length > 255) throw new ArgumentOutOfRangeException(nameof(value));
        return new(0x0E, new[] { (byte)bytes.Length }.Concat(bytes).ToArray());
    }
    public static string ReadOperator(Block block, Encoding? encoding = null) { if (block.Type != 0x0E || block.Data.Length < 1 || block.Byte()+1 != block.Data.Length) throw Invalid(); encoding ??= Encoding.Latin1; if (!encoding.IsSingleByte) throw new ArgumentException("A single-byte encoding is required."); return encoding.GetString(block.Data[1..]); }
    public static Block Navigation(Navigation value)
    {
        if (!float.IsFinite(value.Latitude) || !float.IsFinite(value.Longitude) || Math.Abs(value.Latitude)>90 || Math.Abs(value.Longitude)>180 || value.Angle>360 || value.Speed==255) throw new ArgumentOutOfRangeException(nameof(value));
        Span<byte> bytes = stackalloc byte[14]; BinaryPrimitives.WriteSingleBigEndian(bytes, value.Longitude); BinaryPrimitives.WriteSingleBigEndian(bytes[4..], value.Latitude); BinaryPrimitives.WriteUInt16BigEndian(bytes[8..], value.Altitude); BinaryPrimitives.WriteUInt16BigEndian(bytes[10..], value.Angle); bytes[12]=value.Satellites; bytes[13]=value.Speed ?? 255; return new(0x25, bytes);
    }
    public static Navigation ReadNavigation(Block block) { Require(block, 0x25, 14); var value = new Navigation(BinaryPrimitives.ReadSingleBigEndian(block.Data), BinaryPrimitives.ReadSingleBigEndian(block.Data[4..]), block.UInt16(8), block.UInt16(10), block.Byte(12), block.Byte(13)==255 ? null : block.Byte(13)); _=Navigation(value); return value; }
    public static Block Query(IEnumerable<QueryEntry> entries, BlockRegistry? registry = null)
    {
        registry ??= BlockRegistry.Proto2; var bytes = new List<byte>();
        foreach (var entry in entries) { CheckAddress(entry.Type, entry.Address, registry); bytes.Add(entry.Type); if(entry.Address is byte address) bytes.Add(address); }
        return new(5, bytes.ToArray());
    }
    public static QueryEntry[] ReadQuery(Block block, BlockRegistry? registry = null)
    {
        registry ??= BlockRegistry.Proto2; if (block.Type!=5) throw Invalid(); registry.Length(5, block.Data); var entries = new List<QueryEntry>();
        for(var i=0;i<block.Data.Length;) { var type=block.Byte(i++); entries.Add(new(type, registry.Get(type).HasAddress ? block.Byte(i++) : null)); } return entries.ToArray();
    }
    public static Block Errors(IEnumerable<ErrorEntry> entries, BlockRegistry? registry = null)
    {
        registry ??= BlockRegistry.Proto2; var bytes = new List<byte>();
        foreach (var entry in entries) { CheckAddress(entry.Type, entry.Address, registry); if(!Enum.IsDefined(entry.Error)) throw Invalid(); bytes.Add(entry.Type); if(entry.Address is byte address) bytes.Add(address); bytes.Add((byte)entry.Error); } return new(0x24, bytes.ToArray());
    }
    public static ErrorEntry[] ReadErrors(Block block, BlockRegistry? registry = null)
    {
        registry ??= BlockRegistry.Proto2; if(block.Type!=0x24) throw Invalid(); registry.Length(0x24, block.Data); var entries=new List<ErrorEntry>();
        for(var i=0;i<block.Data.Length;) { var type=block.Byte(i++); byte? address=registry.Get(type).HasAddress ? block.Byte(i++) : null; entries.Add(new(type,(OperationError)block.Byte(i++),address)); } return entries.ToArray();
    }
    public static Block UpdateMarker() => new(6, []);
    private static void CheckAddress(byte type, byte? address, BlockRegistry registry) { if(type is 5 or 6 or 0x24 || registry.Get(type).HasAddress != address.HasValue) throw Invalid(); }
    private static void Require(Block block, byte type, int length) { if(block.Type!=type || block.Data.Length!=length) throw Invalid(); }
    private static ProtocolException Invalid() => new(ProtocolError.InvalidBlock, "Invalid block value or addressing.");
}
