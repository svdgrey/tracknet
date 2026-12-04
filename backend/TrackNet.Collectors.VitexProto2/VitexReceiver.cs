using System.Globalization;
using TrackNet.Gps;
using Vitex.Protocol;
using Vitex.Transport;

namespace TrackNet.Collectors.VitexProto2;

public sealed class VitexReceiver(IGpsStore store, CollectorConnections? connections = null)
{
    public async Task Run(Stream stream, CancellationToken ct)
    {
        await using var connection = new PacketConnection(stream, leaveOpen: true);
        GpsDevice? device = null;
        var registered = await DeviceRegistration.AcceptAsync(connection, async (registration, packet, token) =>
        {
            // UID is the numeric serial number, formatted as in the original Vitex server (minimum 8 digits).
            device = await store.Resolve(new(IdentityKind.SerialNumber, registration.Uid.ToString("D8", CultureInfo.InvariantCulture)), token);
            if (device == null) return AuthorizationResult.Denied;
            var errors = await Process(device, packet, registrationPacket: true, token);
            return errors.Length == 0 ? AuthorizationResult.Accepted : AuthorizationResult.AcceptedDataRejected;
        }, ct);
        if (registered == null || device == null) return;
        using var presence = connections?.Connected(device.ModuleId);
        await using var session = new ProtocolSession(connection, DeviceRegistration.Options(registered));
        await session.RunAsync(async (packet, token) =>
        {
            var errors = await Process(device, packet, registrationPacket: false, token);
            return new(errors.Length == 0 ? [] : [Blocks.Errors(errors)]);
        }, ct);
    }
    public async Task<ErrorEntry[]> Process(GpsDevice device, Packet packet, bool registrationPacket, CancellationToken ct)
    {
        if (await store.Resolve(device.Identity, ct) != device) throw new InvalidDataException("Device assignment is no longer valid.");
        var errors = new List<ErrorEntry>();
        // No device-control commands or silent acknowledgements of unsupported measurements.
        if (packet.Blocks.Any(b => b.Type is 5 or 6 or 0x24 || (!registrationPacket && b.Type == 1))) throw new InvalidDataException("Unexpected control packet.");
        foreach (var block in packet.Blocks.Where(b => b.Type is not (1 or 3 or 4 or 7 or 8 or 0x25 or 0x26 or 0x29)))
            errors.Add(new(block.Type, OperationError.Unsupported, BlockRegistry.Proto2.Get(block.Type).HasAddress ? block.Byte() : null));
        var gps = packet.Blocks.Where(b => b.Type == 0x25).ToArray();
        var distances = packet.Blocks.Where(b => b.Type == 0x29).ToArray();
        if (gps.Length == 0)
        {
            if (distances.Length != 0) errors.Add(new(0x29, OperationError.Failed));
            return errors.ToArray();
        }
        var times = packet.Blocks.Where(b => b.Type == 8).ToArray();
        if (gps.Length != 1 || times.Length != 1 || distances.Length > 1) return [..errors, new(0x25, OperationError.Failed)];
        GpsRecord record;
        try
        {
            var point = Blocks.ReadNavigation(gps[0]);
            record = new(Blocks.ReadTime(times[0]), (decimal)point.Latitude, (decimal)point.Longitude, point.Angle, point.Satellites, point.Speed, distances.Length == 0 ? null : distances[0].UInt16());
            PostgresGpsStore.Validate(record);
        }
        catch (Exception ex) when (ex is ArgumentException or ProtocolException or InvalidDataException or OverflowException)
        { return [..errors, new(0x25, OperationError.Failed)]; }
        // DB failures propagate: neither a successful ACK nor authorization result 0x00 is sent.
        await store.Save(device, [record], ct);
        return errors.ToArray();
    }
}
