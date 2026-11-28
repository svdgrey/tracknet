using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using Vitex.Protocol;
using Xunit;

namespace Vitex.Tests;

public sealed class ProtocolTests
{
    private readonly PacketCodec codec = new();
    [Fact]
    public void CrcMatchesStandardX25CheckVector() => Assert.Equal(0x906E, PacketCodec.Crc("123456789"u8));
    [Fact]
    public void ManualGoldenFrameAndEveryFragmentBoundary()
    {
        // Independently assembled: packet 0x17, WaitAnswer, DateTime 1, meter 2 = 1000 litres.
        byte[] payload = [0x17,2,8,0,0,0,1,0x15,2,0,0,3,0xE8];
        var frame = Frame(payload);
        var packet = new Packet(0x17,PacketFlags.WaitAnswer,[Blocks.Time(DateTimeOffset.FromUnixTimeSeconds(1)),Block.PeripheralDWord(0x15,2,1000)]);
        Assert.Equal(frame,codec.Encode(packet)); Assert.Equal(1000u,codec.Decode(frame).Blocks[1].UInt32(1));
        for (var i=1;i<frame.Length;i++)
        {
            var partial = new ReadOnlySequence<byte>(frame.AsMemory(0,i)); var original=partial.Length;
            Assert.False(codec.TryDecode(ref partial,out _)); Assert.Equal(original,partial.Length);
            var first=new Segment(frame.AsMemory(0,i)); var last=first.Append(frame.AsMemory(i)); var sequence=new ReadOnlySequence<byte>(first,0,last,last.Memory.Length);
            Assert.True(codec.TryDecode(ref sequence,out var parsed)); Assert.True(sequence.IsEmpty); Assert.Equal(frame,codec.Encode(parsed!));
        }
        var concatenated=new ReadOnlySequence<byte>(frame.Concat(frame).ToArray()); Assert.True(codec.TryDecode(ref concatenated,out _)); Assert.Equal(frame.Length,concatenated.Length); Assert.True(codec.TryDecode(ref concatenated,out _)); Assert.True(concatenated.IsEmpty);
    }
    [Fact]
    public void UnknownTruncatedOversizedAndCorruptPacketsAreRejected()
    {
        var frame=Frame([1,0,8,0,0,0,1]); frame[^1]^=1;
        Assert.Equal(ProtocolError.InvalidCrc,Assert.Throws<ProtocolException>(()=>codec.Decode(frame)).Error);
        Assert.Equal(ProtocolError.UnknownBlock,Assert.Throws<ProtocolException>(()=>codec.Decode(Frame([1,0,0xFF]))).Error);
        Assert.Equal(ProtocolError.TruncatedBlock,Assert.Throws<ProtocolException>(()=>codec.Decode(Frame([1,0,8,0]))).Error);
        Assert.Equal(ProtocolError.InvalidFlags,Assert.Throws<ProtocolException>(()=>codec.Decode(Frame([1,0x80]))).Error);
        var shortFrame=Frame([1,0]); shortFrame[2]=3; Assert.Throws<ProtocolException>(()=>codec.Decode(shortFrame));
        Assert.Throws<ProtocolException>(()=>new PacketCodec(maxBodyLength:4).Encode(new(1,0,[Block.Scalar(9,0)])));
        var invalidHeader=Frame([1,0]); invalidHeader[0]=0; Assert.Throws<ProtocolException>(()=>codec.Decode(invalidHeader));
    }
    [Fact]
    public void EverySpecifiedFixedBlockPreservesExactBytes()
    {
        foreach(var layout in BlockRegistry.Proto2.Layouts.Where(l=>l.Shape==BlockShape.Fixed))
        {
            var data=Enumerable.Range(0,layout.Size).Select(i=>(byte)i).ToArray();
            var frame=codec.Encode(new(1,0,[new(layout.Type,data)])); var result=Assert.Single(codec.Decode(frame).Blocks);
            Assert.Equal(layout.Type,result.Type); Assert.Equal(data,result.Data.ToArray());
            Assert.Throws<ProtocolException>(()=>codec.Encode(new(1,0,[new(layout.Type,new byte[layout.Size+1])])));
        }
        Assert.Equal(43,BlockRegistry.Proto2.Layouts.Count);
    }
    [Fact]
    public void QueriesErrorsAndUpdatesUsePeripheralAddresses()
    {
        QueryEntry[] query=[new(3),new(0x15,2),new(0x27,7)]; var block=Blocks.Query(query);
        Assert.Equal(new byte[]{3,0x15,2,0x27,7},block.Data.ToArray()); Assert.Equal(query,Blocks.ReadQuery(codec.Decode(codec.Encode(new(1,0,[block]))).Blocks[0]));
        ErrorEntry[] errors=[new(0x15,OperationError.Unsupported,2),new(3,OperationError.Failed)]; Assert.Equal(errors,Blocks.ReadErrors(Blocks.Errors(errors)));
        Assert.Throws<ProtocolException>(()=>Blocks.Query([new(0x15)])); Assert.Throws<ProtocolException>(()=>codec.Decode(Frame([1,0,5,0x15])));
        Assert.Throws<ProtocolException>(()=>codec.Decode(Frame([1,0,0x24,3,0])));
        Assert.Throws<ProtocolException>(()=>codec.Encode(new(1,0,[block,Block.Scalar(9,0)])));
        var updated=codec.Decode(codec.Encode(new(1,PacketFlags.WaitAnswer,[Blocks.UpdateMarker(),new(0x12,new byte[]{2,100})])));
        Assert.Equal(2,updated.Blocks.Count); Assert.Equal(6,updated.Blocks[0].Type); Assert.Equal(new byte[]{2,100},updated.Blocks[1].Data.ToArray());
    }
    [Fact]
    public void RegistrationUtcBcdAndInvalidSpeedFollowSpecification()
    {
        var registration=new Registration(12345678,0x42,0x100,0x200,BehaviorFlags.Online|BehaviorFlags.NeedTime);
        Assert.Equal(registration,Blocks.ReadRegistration(Blocks.Registration(registration)));
        Assert.Equal(AuthorizationResult.AcceptedDataRejected,Blocks.ReadAuthorization(new(2,new byte[]{1})));
        var time=new DateTimeOffset(2024,1,1,12,0,0,TimeSpan.FromHours(2)); Assert.Equal(time.ToUniversalTime(),Blocks.ReadTime(Blocks.Time(time))); Assert.Equal(TimeSpan.Zero,Blocks.ReadTime(Blocks.Time(time)).Offset);
        Assert.Equal(new Timeouts(30,300),Blocks.ReadTimeouts(Blocks.Timeouts(new())));
        Assert.Equal("123456789012345",Blocks.ReadDigits(Blocks.Digits(BlockType.Imei,"123456789012345")));
        Assert.Equal("1234567890123456789",Blocks.ReadDigits(Blocks.Digits(BlockType.Iccid,"1234567890123456789")));
        Assert.Throws<ProtocolException>(()=>Blocks.ReadDigits(new(3,new byte[8])));
        Assert.Throws<ArgumentException>(()=>Blocks.Digits(BlockType.Imei,"12345678901234A"));
        var gps=new Navigation(-30.25f,50.5f,100,180,8,null); Assert.Equal(gps,Blocks.ReadNavigation(Blocks.Navigation(gps))); Assert.Equal(255,Blocks.Navigation(gps).Byte(13));
        Assert.Throws<ArgumentOutOfRangeException>(()=>Blocks.Navigation(gps with { Latitude=float.NaN }));
    }
    [Fact]
    public void StringsAreOneByteAndNeverSilentlyTruncated()
    {
        Assert.Equal("Operator",Blocks.ReadOperator(Blocks.Operator("Operator")));
        Assert.Equal(new string('x',255),Blocks.ReadOperator(Blocks.Operator(new string('x',255))));
        Assert.Throws<ArgumentOutOfRangeException>(()=>Blocks.Operator(new string('x',256)));
        Assert.Throws<EncoderFallbackException>(()=>Blocks.Operator("Київ"));
        Assert.Throws<ArgumentException>(()=>Blocks.Operator("a",Encoding.UTF8));
        Assert.Throws<ProtocolException>(()=>codec.Decode(Frame([1,0,0x0E,5,65])));
    }
    [Fact]
    public void ExplicitExtensionWorksWithoutReflection()
    {
        var extended=new PacketCodec(new(BlockRegistry.Proto2.Layouts.Append(new(0x70,BlockShape.Fixed,2))));
        var bytes=extended.Encode(new(2,0,[Block.Word(0x70,123)])); Assert.Equal(123,extended.Decode(bytes).Blocks[0].UInt16()); Assert.Throws<ProtocolException>(()=>codec.Decode(bytes));
    }
    [Fact]
    public void NonGpsMeasurementsPreserveUnitsAndSignedValues()
    {
        Assert.Equal(12.3m,Measurements.ReadVoltage(Measurements.Voltage(12.3m)));
        Assert.Equal(3.7m,Measurements.ReadVoltage(Measurements.Voltage(3.7m,backup:true)));
        Assert.Equal(-40,Measurements.ReadTemperature(Measurements.Temperature(-40)));
        Assert.Equal(new PeripheralValue(7,uint.MaxValue),Measurements.ReadMeterLitres(Measurements.MeterLitres(7,uint.MaxValue)));
        Assert.Equal(new PeripheralValue(2,1234),Measurements.ReadPressureMillibars(Measurements.PressureMillibars(2,1234)));
        Assert.Equal(new PeripheralValue(3,100),Measurements.ReadValveOpening(Measurements.ValveOpening(3,100)));
        Assert.Equal(uint.MaxValue*100UL,Measurements.ReadMileageMeters(Block.DWord(0x2A,uint.MaxValue)));
        Assert.Throws<ArgumentOutOfRangeException>(()=>Measurements.Voltage(1.23m));
        Assert.Throws<ArgumentOutOfRangeException>(()=>Measurements.ValveOpening(0,101));
        Assert.Throws<ProtocolException>(()=>codec.Encode(new(1,0,[Blocks.UpdateMarker(),Blocks.Query([new(3)])])));
    }
    [Fact]
    public void FullUnsignedLengthIsSupportedOnlyWhenExplicitlyEnabled()
    {
        var extended=new PacketCodec(new([new(0x70,BlockShape.Fixed,40000)]),maxBodyLength:65535);
        var packet=new Packet(1,0,[new(0x70,new byte[40000])]); var frame=extended.Encode(packet);
        Assert.Equal(40005,BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(1)));
        Assert.Equal(40000,Assert.Single(extended.Decode(frame).Blocks).Data.Length);
        Assert.Throws<ProtocolException>(()=>codec.Decode(frame));
    }
    // Table-free independent CRC implementation expressed bit by bit, not a call back into PacketCodec.
    internal static byte[] Frame(byte[] payload)
    {
        var crc=65535;
        foreach(var b in payload) for(var bit=0;bit<8;bit++) { var mix=(crc^(b>>bit))&1; crc>>=1; if(mix!=0) crc^=0x8408; }
        crc^=65535; var frame=new byte[payload.Length+5]; frame[0]=0xD8; BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(1),(ushort)(payload.Length+2)); payload.CopyTo(frame,3); BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(frame.Length-2),(ushort)crc); return frame;
    }
    private sealed class Segment : ReadOnlySequenceSegment<byte>
    {
        public Segment(ReadOnlyMemory<byte> memory) { Memory = memory; }
        public Segment Append(ReadOnlyMemory<byte> next) { var result=new Segment(next){RunningIndex=RunningIndex+Memory.Length}; Next=result; return result; }
    }
}
