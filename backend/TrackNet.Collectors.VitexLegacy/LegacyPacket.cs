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
        if(body.Length<8 || body.Length>MaxBody)
            throw new InvalidDataException($"Invalid legacy body length: {body.Length}; expected 8..{MaxBody}.");
        var receivedCrc = BinaryPrimitives.ReadUInt16BigEndian(body[^2..]);
        var calculatedCrc = Crc(body[..^2]);
        if (receivedCrc != calculatedCrc)
            throw new InvalidDataException($"Invalid legacy CRC: received 0x{receivedCrc:X4}, calculated 0x{calculatedCrc:X4}.");
        if (body[1] == 0x07)
        {
            // Automate v1.9 SYNC ACK: six calendar bytes, no UID. GPS firmware may
            // use this reply too; its device identity is the already registered socket.
            if (body.Length != 10) throw new InvalidDataException("Invalid SYNC ACK length; expected six calendar bytes.");
            try { _ = new DateTime(2000 + body[2], body[3], body[4], body[5], body[6], body[7]); }
            catch (ArgumentOutOfRangeException ex) { throw new InvalidDataException("Invalid SYNC ACK calendar.", ex); }
            return new(body[0], body[1], 0, body[2..^2].ToArray());
        }
        var packet = new LegacyPacket(body[0],body[1],BinaryPrimitives.ReadUInt32BigEndian(body[2..]),body[6..^2].ToArray());
        if(packet.Uid==0) throw new InvalidDataException("Invalid legacy UID.");
        switch(packet.Type)
        {
            case 0: _ = packet.AcknowledgementError(); break;
            case 0x12: _=packet.Position(); break;
            case 0x0d: _=packet.DeviceDetails(); break;
            default: throw new InvalidDataException($"Unsupported legacy packet type: 0x{packet.Type:X2}.");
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

    public byte AcknowledgementError()
    {
        // Askoit's OKPacket.Deserialize reads a byte ErrorNo after UID, without
        // requiring the payload to end there. Deployed GPS devices also send
        // four-byte ACK payloads. Preserve the first-byte semantics; the trailing
        // three bytes are opaque, not a newly inferred 32-bit error code.
        if (Type != 0 || Payload.Length is not (1 or 4))
            throw new InvalidDataException($"Invalid ACK payload length: {Payload.Length}; expected 1 or 4 for type 0x00.");
        return Payload[0];
    }
    public TimeSpan AnswerWaitTime()
    {
        return TimeSpan.FromSeconds(Settings().TimeWaitSeconds);
    }
    public (int TimeoutSeconds,int SyncSeconds) Configuration()
    {
        var settings = Settings();
        return (settings.PositionInactivitySeconds, settings.SyncAfterIdleSeconds);
    }
    public LegacyConfiguration Settings()
    {
        var p=Payload.AsSpan(); if(p.Length<5) throw new InvalidDataException("Short configuration.");
        var offset=BinaryPrimitives.ReadUInt16BigEndian(p[2..])>=0x253?22:4;
        if(p.Length<=offset) throw new InvalidDataException("Short configuration identifiers.");
        var version=p[offset++];
        var length=version switch {3=>69,4=>75,5 or 6=>77,_=>throw new InvalidDataException($"Unsupported configuration version: {version}.")};
        if(p.Length!=offset+length) throw new InvalidDataException($"Invalid configuration length: {p.Length}; expected {offset+length} for version {version}.");
        p=p[offset..];
        var sync=version==3?0:BinaryPrimitives.ReadUInt16BigEndian(p[73..]);
        var distance=version>=5?BinaryPrimitives.ReadUInt16BigEndian(p[75..]):0;
        return new(p[0], BinaryPrimitives.ReadUInt16BigEndian(p[5..]), BinaryPrimitives.ReadUInt16BigEndian(p[7..]), sync, distance);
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
        // Both versions follow the original TrackerVersion.ToString (decimal bytes, not BCD).
        return new("Vitex", $"ВРД Legacy {FormatVersion(hardware)}", FormatVersion(firmware),
            Uid.ToString(System.Globalization.CultureInfo.InvariantCulture), imei)
        {
            PreviousDeviceName = $"Vitex Legacy (HW 0x{hardware:X4})"
        };
    }
    private static string FormatVersion(ushort version) =>
        System.FormattableString.Invariant($"{version >> 8}.{version & 255:D2}");
    public GpsRecord Position()
    {
        var p=Payload.AsSpan();
        if(p.Length<1) throw new InvalidDataException("Empty GPS payload.");
        if((p[0] is not (2 or 3 or 4)) || p.Length!=(p[0]==4?33:32))
            throw new InvalidDataException($"Invalid GPS version/length: version {p[0]}, length {p.Length}.");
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
        try { PostgresGpsStore.Validate(record); }
        catch (InvalidDataException ex)
        {
            // Safe decoded fields only: no raw packet, configuration or credentials.
            throw new InvalidDataException(FormattableString.Invariant(
                $"Invalid legacy GPS record: version {p[0]}, UTC {time:O}, server UTC {DateTimeOffset.UtcNow:O}, latitude {lat}, longitude {lon}, direction {direction}, satellites {satellites}, speed {speed}, distance {distance}."), ex);
        }
        return record;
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
