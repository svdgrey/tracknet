using TrackNet.Gps.Tracing;
using System.Buffers.Binary;
using Vitex.Automate;

namespace TrackNet.Collectors.Automate;

public static class AutomateTrace
{
    public static PacketInspection Inspect(byte[] wire, AutomateWireProfile profile)
    {
        var frame = AutomateCodec.DecodeBody(wire.AsSpan(3));
        object? decoded = null;
        string? error = null;
        try { decoded = frame.Type switch
        {
            AutomatePacketType.Register or AutomatePacketType.Register2 => AutomateCodec.ReadRegistration(frame),
            AutomatePacketType.Status => AutomateCodec.ReadStatus(frame),
            AutomatePacketType.Ack => new { errorCode = AutomateCodec.ReadAcknowledgement(frame, profile) },
            AutomatePacketType.Sync or AutomatePacketType.SyncAck => AutomateCodec.ReadCalendar(frame.Data),
            AutomatePacketType.Authorization => ReadAuth(frame.Data),
            AutomatePacketType.SetOutputs => ReadOutputs(frame.Data),
            _ => null
        }; }
        catch (Exception ex) when (ex is IOException or ArgumentException) { error = ex.Message; }
        return new($"{frame.Type} · № {frame.Number}", new { frame.Number, type = frame.Type.ToString(), decoded, decodeError = error, payloadHex = Convert.ToHexString(frame.Data) });
    }
    private static object ReadAuth(byte[] data)
    {
        if (data.Length != 7) throw new InvalidDataException("Invalid AUTH length.");
        return new { mode = data[0], calendar = AutomateCodec.ReadCalendar(data.AsSpan(1)) };
    }
    private static object ReadOutputs(byte[] data)
    {
        if (data.Length < 3 || data[2] > 8 || data.Length != 3 + data[2] * 5) throw new InvalidDataException("Invalid SET OUTPUTS length.");
        var analog = Enumerable.Range(0, data[2]).Select(i => new { index = data[3 + i * 5], value = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(4 + i * 5)) }).ToArray();
        return new { digitalValue = data[0], digitalMask = data[1], analog };
    }
}
