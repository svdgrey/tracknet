using System.Text.Json;
using TrackNet.Gps;
using TrackNet.Gps.Messaging;
using Vitex.Messages;

namespace TrackNet.Collectors.VitexLegacy;

public sealed class LegacyCommandSession(GpsDevice device, IGpsStore store, LegacyTransactions transactions, TimeSpan answerWaitTime) : IDeviceCommandSession
{
    public string DeviceId => CollectorMessaging.DeviceKey("vitex-legacy", device.ModuleId);
    public DeviceCapabilities Capabilities { get; } = answerWaitTime > TimeSpan.Zero
        ? CollectorMessaging.ReadCapabilities("configuration.read")
        : new(new Dictionary<string, DriverProperty>(), new Dictionary<string, DriverCommand>());

    public async Task<DevicePacket> Execute(DevicePacket command, CancellationToken ct)
    {
        MessageProtocol.ValidateCommand((CommandMessage)command.Messages[0], Capabilities);
        if (command.DeviceId != DeviceId || await store.Resolve(device.Identity, ct) != device)
            throw new InvalidDataException("Legacy command target is no longer authorized.");
        var reply = await transactions.SendAndWaitAsync(0x0c, ReadOnlyMemory<byte>.Empty, 0x0d, answerWaitTime, ct);
        var details = reply.DeviceDetails();
        var settings = reply.Settings();
        // Do not put APN passwords, IMEI or raw configuration into command history.
        var data = new UpdateMessage(Guid.NewGuid(), new()
        {
            ["manufacturer"] = JsonSerializer.SerializeToElement(details.Manufacturer),
            ["deviceName"] = JsonSerializer.SerializeToElement(details.DeviceName),
            ["firmwareVersion"] = JsonSerializer.SerializeToElement(details.FirmwareVersion),
            ["timeWaitSeconds"] = JsonSerializer.SerializeToElement(settings.TimeWaitSeconds),
            ["timeSendSeconds"] = JsonSerializer.SerializeToElement(settings.TimeSendSeconds),
            ["timeStopSendSeconds"] = JsonSerializer.SerializeToElement(settings.TimeStopSendSeconds),
            ["timeSyncMinutes"] = JsonSerializer.SerializeToElement(settings.TimeSyncMinutes),
            ["sendDistanceMeters"] = JsonSerializer.SerializeToElement(settings.SendDistanceMeters)
        });
        return CollectorMessaging.Result(command, true, null, data);
    }
}
