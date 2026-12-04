using System.Buffers.Binary;
using TrackNet.Gps;

namespace TrackNet.Collectors.VitexLegacy;

// Wire layout follows tracknet.old/collectors/askoit (all integers and IEEE floats are big endian).
public sealed record LegacyPacket(byte Number, byte Type, uint Uid, byte[] Payload)
{
    public const int MaxBody = 512;
    public static ushort Crc(ReadOnlySpan<byte> bytes)
    {
        ushort crc = 0xffff;
        foreach(var b in bytes) { crc ^= b; for(var bit=0;bit<8;bit++) crc=(ushort)((crc>>1)^((crc&1)!=0?0x8408:0)); }
        return (ushort)(crc^0xffff);
    }
    public static LegacyPacket Decode(ReadOnlySpan<byte> body)
    {
        if(body.Length<8 || body.Length>MaxBody || Crc(body[..^2])!=BinaryPrimitives.ReadUInt16BigEndian(body[^2..])) throw new InvalidDataException("Invalid legacy frame CRC/length.");
        var packet = new LegacyPacket(body[0],body[1],BinaryPrimitives.ReadUInt32BigEndian(body[2..]),body[6..^2].ToArray());
        if(packet.Uid==0) throw new InvalidDataException("Invalid legacy UID.");
        switch(packet.Type)
        {
            case 0: if(packet.Payload.Length!=1) throw new InvalidDataException("Invalid ACK."); break;
            case 0x12: _=packet.Position(); break;
            case 0x0d: _=packet.DeviceDetails(); break;
            default: throw new InvalidDataException("Unsupported legacy packet.");
        }
        return packet;
    }
    public static byte[] Frame(byte number,byte type,ReadOnlySpan<byte> payload)
    {
        var result=new byte[payload.Length+7]; result[0]=0xd7;
        BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(1),(ushort)(payload.Length+4));
        result[3]=number;result[4]=type;payload.CopyTo(result.AsSpan(5));
        BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(result.Length-2),Crc(result.AsSpan(3,result.Length-5)));
        return result;
    }
    public byte[] Ack() => Frame(Number,0,new byte[5]); // Original server sends UID=0, ErrorNo=0.
    public (int TimeoutSeconds,int SyncSeconds) Configuration()
    {
        var p=Payload.AsSpan(); if(p.Length<5) throw new InvalidDataException("Short configuration.");
        var offset=BinaryPrimitives.ReadUInt16BigEndian(p[2..])>=0x253?22:4;
        if(p.Length<=offset) throw new InvalidDataException("Short configuration identifiers.");
        var version=p[offset++];
        var length=version switch {3=>69,4=>75,5 or 6=>77,_=>throw new InvalidDataException("Unsupported configuration version.")};
        if(p.Length!=offset+length) throw new InvalidDataException("Invalid configuration length.");
        p=p[offset..];
        var timeout=Math.Max(BinaryPrimitives.ReadUInt16BigEndian(p[5..]),BinaryPrimitives.ReadUInt16BigEndian(p[7..]))+60;
        var sync=version==3?0:BinaryPrimitives.ReadUInt16BigEndian(p[73..]);
        return (timeout,sync==0?0:Math.Max(30,(sync-1)*60));
    }
    public GpsDeviceDetails DeviceDetails()
    {
        _ = Configuration(); // Validate the complete config before reading passport fields.
        var p = Payload.AsSpan();
        var hardware = BinaryPrimitives.ReadUInt16BigEndian(p);
        var firmware = BinaryPrimitives.ReadUInt16BigEndian(p[2..]);
        string? imei = null;
        if (firmware >= 0x253)
        {
            var digits = Convert.ToHexString(p.Slice(4, 8));
            if (digits[^1] != 'F' || digits[..^1].Any(c => c is < '0' or > '9'))
                throw new InvalidDataException("Invalid legacy IMEI.");
            imei = digits[..^1];
        }
        // No model catalogue is present in this protocol; preserve the hardware code explicitly.
        // Firmware formatting follows the original TrackerVersion.ToString (decimal bytes).
        return new("Vitex", $"Vitex Legacy (HW 0x{hardware:X4})",
            System.FormattableString.Invariant($"{firmware >> 8}.{firmware & 255:D2}"),
            Uid.ToString(System.Globalization.CultureInfo.InvariantCulture), imei);
    }
    public GpsRecord Position()
    {
        var p=Payload.AsSpan();
        if(p.Length<1 || (p[0] is not (2 or 3 or 4)) || p.Length!=(p[0]==4?33:32)) throw new InvalidDataException("Invalid GPS version/length.");
        var state=BinaryPrimitives.ReadUInt16BigEndian(p[1..]);
        DateTimeOffset time;
        try { time=new(2000+p[3],p[4],p[5],p[6],p[7],p[8],TimeSpan.Zero); }
        catch(ArgumentOutOfRangeException ex) { throw new InvalidDataException("Invalid GPS time.",ex); }
        var lat=p[0]==2?Degrees(p[9..]):Float(p[9..]);
        var lon=p[0]==2?Degrees(p[13..]):Float(p[13..]);
        var speed=p[17];var direction=BinaryPrimitives.ReadUInt16BigEndian(p[18..]);var satellites=p[20];
        var distance=p[0]==4?Float(p[21..]):BinaryPrimitives.ReadUInt16BigEndian(p[22..]);
        if(distance<0 || distance>int.MaxValue) throw new InvalidDataException("Invalid distance.");
        var io=p[0]==4?25:24;
        var inputs=new GpsLegacyInputs(state,p[io],p[io+1],p[io+2],p[io+3],p[io+4],p[io+5]);
        var telemetry=new GpsTelemetry("vitex-legacy",state,0,0,[new(0,Convert.ToHexString(p))]);
        var record=new GpsRecord(time,lat,lon,direction,satellites,speed,(int)distance,telemetry,inputs);
        PostgresGpsStore.Validate(record);return record;
    }
    private static decimal Float(ReadOnlySpan<byte> p)
    {
        var value=BinaryPrimitives.ReadSingleBigEndian(p);
        if(!float.IsFinite(value)) throw new InvalidDataException("Invalid float.");
        try{return (decimal)value;}catch(OverflowException ex){throw new InvalidDataException("Float out of range.",ex);}
    }
    private static decimal Degrees(ReadOnlySpan<byte> p)
    {
        var whole=BinaryPrimitives.ReadUInt16BigEndian(p);var fraction=BinaryPrimitives.ReadUInt16BigEndian(p[2..]);
        if(whole%100>=60 || fraction>9999) throw new InvalidDataException("Invalid GPS minutes.");
        return whole/100+(whole%100+fraction/10000m)/60m;
    }
}
