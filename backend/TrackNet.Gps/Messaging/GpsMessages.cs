using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Vitex.Messages;

namespace TrackNet.Gps.Messaging;

/// <summary>Stable identities for accepted telemetry and its shared JSON representation.</summary>
internal static class GpsMessages
{
    internal static DevicePacket CreatePacket(string protocol, GpsDevice device, GpsRecord record)
    {
        var key = CollectorMessaging.DeviceKey(protocol, device.ModuleId);
        var data = JsonSerializer.SerializeToElement(new { vehicleId = device.VehicleId, position = record }, MessageProtocol.Json);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key + "\n" + data.GetRawText()));
        // Valid GPS retains stable device-time deduplication. Invalid GPS uses server
        // time: a frozen device clock must not collapse separate peripheral events.
        return new(new Guid(hash.AsSpan(0, 16)), key, null, record.Time, null,
            [new EventMessage(new Guid(hash.AsSpan(16, 16)), "gps.position", data)]);
    }
}
