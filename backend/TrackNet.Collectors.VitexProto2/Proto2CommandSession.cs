using System.Text.Json;
using TrackNet.Gps;
using TrackNet.Gps.Messaging;
using Vitex.Messages;
using Vitex.Protocol;
using Vitex.Transport;

namespace TrackNet.Collectors.VitexProto2;

public sealed class Proto2CommandSession(GpsDevice device, IGpsStore store, IProtocolSession session) : IDeviceCommandSession
{
    public string DeviceId => CollectorMessaging.DeviceKey("vitex-proto2", device.ModuleId);
    public DeviceCapabilities Capabilities { get; } = CollectorMessaging.ReadCapabilities("time.read");

    public async Task<DevicePacket> Execute(DevicePacket command, CancellationToken ct)
    {
        MessageProtocol.ValidateCommand((CommandMessage)command.Messages[0], Capabilities);
        if (command.DeviceId != DeviceId || await store.Resolve(device.Identity, ct) != device)
            throw new InvalidDataException("Proto2 command target is no longer authorized.");
        var reply = await session.QueryAsync([new QueryEntry(8)], ct);
        var errors = reply.Blocks.Where(b => b.Type == (byte)BlockType.ErrorsData).SelectMany(b => Blocks.ReadErrors(b)).ToArray();
        if (errors.Length != 0) return CollectorMessaging.Result(command, false, "device-error");
        var times = reply.Blocks.Where(b => b.Type == 8).ToArray();
        if (times.Length != 1) throw new InvalidDataException("Device did not return the requested time.");
        return CollectorMessaging.Result(command, true, null, new UpdateMessage(Guid.NewGuid(), new()
        {
            ["time"] = JsonSerializer.SerializeToElement(Blocks.ReadTime(times[0]))
        }));
    }
}
