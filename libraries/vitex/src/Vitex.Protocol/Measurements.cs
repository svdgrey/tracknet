namespace Vitex.Protocol;

public sealed record PeripheralValue(byte Address, uint Value);
public static class Measurements
{
    public static Block Voltage(decimal volts, bool backup = false)
    {
        if (volts is < 0 or > 25.5m || volts*10 != decimal.Truncate(volts*10)) throw new ArgumentOutOfRangeException(nameof(volts));
        return Block.Scalar(backup ? (byte)0x0B : (byte)0x0A, (byte)(volts*10));
    }
    public static decimal ReadVoltage(Block block) { if(block.Type is not (0x0A or 0x0B) || block.Data.Length!=1) throw Invalid(); return block.Byte()/10m; }
    public static Block Temperature(sbyte celsius) => Block.Scalar(0x0C,unchecked((byte)celsius));
    public static sbyte ReadTemperature(Block block) { if(block.Type!=0x0C || block.Data.Length!=1) throw Invalid(); return unchecked((sbyte)block.Byte()); }
    public static Block MeterLitres(byte address,uint litres) => Block.PeripheralDWord(0x15,address,litres);
    public static PeripheralValue ReadMeterLitres(Block block) { if(block.Type!=0x15 || block.Data.Length!=5) throw Invalid(); return new(block.Byte(),block.UInt32(1)); }
    public static Block PressureMillibars(byte address,ushort millibars) { var value=Block.Word(0x19,millibars); return new(0x19,new[]{address}.Concat(value.Data.ToArray()).ToArray()); }
    public static PeripheralValue ReadPressureMillibars(Block block) { if(block.Type!=0x19 || block.Data.Length!=3) throw Invalid(); return new(block.Byte(),block.UInt16(1)); }
    public static Block ValveOpening(byte address,byte percent) => percent<=100 ? new(0x12,new[]{address,percent}) : throw new ArgumentOutOfRangeException(nameof(percent));
    public static PeripheralValue ReadValveOpening(Block block) { if(block.Type!=0x12 || block.Data.Length!=2 || block.Byte(1)>100) throw Invalid(); return new(block.Byte(),block.Byte(1)); }
    public static ulong ReadMileageMeters(Block block) { if(block.Type!=0x2A || block.Data.Length!=4) throw Invalid(); return block.UInt32()*100UL; }
    private static ProtocolException Invalid() => new(ProtocolError.InvalidBlock,"Invalid measurement block.");
}
