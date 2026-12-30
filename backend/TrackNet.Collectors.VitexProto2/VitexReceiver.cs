using System.Globalization;
using TrackNet.Gps;
using TrackNet.Gps.Messaging;
using Vitex.Messages;
using Vitex.Protocol;
using Vitex.Transport;

namespace TrackNet.Collectors.VitexProto2;

public sealed class VitexReceiver(IGpsStore store, CollectorConnections? connections = null, DeviceMessageManager? messages = null)
{
    private readonly CollectorConnections registry = connections ?? new();

    public async Task Run(Stream stream, CancellationToken ct)
    {
        var reception = new GpsReception();
        await using var connection = new PacketConnection(stream, leaveOpen: true);
        GpsDevice? device = null;
        var registered = await DeviceRegistration.AcceptAsync(connection, async (registration, packet, token) =>
        {
            // UID is the numeric serial number, formatted as in the original Vitex server (minimum 8 digits).
            var imeiBlocks = packet.Blocks.Where(b => b.Type == (byte)BlockType.Imei).ToArray();
            if (imeiBlocks.Length > 1) throw new InvalidDataException("Duplicate IMEI blocks.");
            var imei = imeiBlocks.Length == 0 ? null : Blocks.ReadDigits(imeiBlocks[0]);
            var serial = registration.Uid.ToString("D8", CultureInfo.InvariantCulture);
            var details = DeviceDetails(registration) with { SerialNumber = serial, Imei = imei };
            var identity = imei == null ? new GpsIdentity(IdentityKind.SerialNumber, serial, details.Manufacturer, details.DeviceName) : new GpsIdentity(IdentityKind.Imei, imei);
            device = await store.Register(identity, details, token);
            if (device == null) return AuthorizationResult.Denied;
            var errors = await Process(device, packet, registrationPacket: true, token, reception);
            return errors.Length == 0 ? AuthorizationResult.Accepted : AuthorizationResult.AcceptedDataRejected;
        }, ct);
        if (registered == null || device == null) return;
        await using IProtocolSession session = new ProtocolSession(connection, DeviceRegistration.Options(registered));
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var presence = await registry.ConnectedAsync(device.ModuleId, lifetime, reception);
        var receive = session.RunAsync(async (packet, token) =>
        {
            var errors = await Process(device, packet, registrationPacket: false, token, reception);
            return new(errors.Length == 0 ? [] : [Blocks.Errors(errors)]);
        }, lifetime.Token);
        var dispatch = messages?.RunConnected(new Proto2CommandSession(device, store, session), lifetime.Token);
        try
        {
            await (dispatch == null ? receive : await Task.WhenAny(receive, dispatch));
        }
        finally
        {
            await lifetime.CancelAsync();
            // ProtocolSession owns its reads and cancels pending wire transactions on disconnect.
            await session.DisposeAsync();
            foreach (var work in new[] { receive, dispatch })
                if (work != null) try { await work; } catch (Exception) { /* Observe both tasks during shutdown. */ }
        }
    }
    public static GpsDeviceDetails DeviceDetails(Registration registration)
    {
        // Exact codes from the protocol table: do not mask communication bits (0x01 != 0x41).
        var model = registration.DeviceModel switch
        {
            0x02 => "06.010", 0x03 => "06.011", 0x04 => "06.012-2", 0x05 => "06.012-4",
            0x06 => "06.013", 0x07 => "06.014-2", 0x08 => "06.014-4", 0x09 => "06.014-1",
            0x0A => "06.015", 0x0B => "06.016G", 0x0C => "06.017G", 0x21 => "02.021",
            0x41 => "06.017E", 0x42 => "05.010", 0x43 => "05.011", 0x44 => "06.012-2E",
            0x45 => "06.016E", 0xC0 => "05.38",
            _ => $"Proto2 0x{registration.DeviceModel:X2}"
        };
        // The specification defines UInt16 values, not a major/minor or BCD encoding.
        return new("Vitex", model + " (HW " + registration.HardwareVersion.ToString(CultureInfo.InvariantCulture) + ")",
            registration.FirmwareVersion.ToString(CultureInfo.InvariantCulture));
    }
    public async Task<ErrorEntry[]> Process(GpsDevice device, Packet packet, bool registrationPacket, CancellationToken ct, GpsReception? reception = null)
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
        }
        catch (Exception ex) when (ex is ArgumentException or ProtocolException or InvalidDataException or OverflowException)
        { return [..errors, new(0x25, OperationError.Failed)]; }
        // DB failures propagate: neither a successful ACK nor authorization result 0x00 is sent.
        await store.SaveWithCount(device, [record], ct, reception);
        return errors.ToArray();
    }
}
