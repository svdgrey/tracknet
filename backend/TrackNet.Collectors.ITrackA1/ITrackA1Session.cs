using TrackNet.Gps;

namespace TrackNet.Collectors.ITrackA1;

public sealed class ITrackA1Session(IGpsStore store, CollectorConnections connections)
{
    public async Task Run(Stream stream, CancellationToken ct)
    {
        var reception = new GpsReception();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        ct = lifetime.Token;
        GpsDevice? device = null;
        IDisposable? presence = null;
        var frame = new byte[62];
        uint previous = 0;
        DateTimeOffset last = DateTimeOffset.MinValue;
        try
        {
            while (true)
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(TimeSpan.FromMinutes(10));
                if (await stream.ReadAsync(frame.AsMemory(0, 1), deadline.Token) == 0) return;
                deadline.CancelAfter(TimeSpan.FromSeconds(30));
                await stream.ReadExactlyAsync(frame.AsMemory(1, 15), deadline.Token);
                int size = ITrackA1Packet.FrameSize(frame);
                await stream.ReadExactlyAsync(frame.AsMemory(16, size - 16), deadline.Token);
                var packet = ITrackA1Packet.Parse(frame.AsSpan(0, size));
                var identity = new GpsIdentity(IdentityKind.Imei, packet.ModemId);
                if (device == null)
                {
                    // The old receiver also used the decimal modem ID as the IMEI lookup key.
                    // Only full IMEIs can be registered automatically.
                    if (packet.ModemId.Length == 15)
                        device = await store.Register(identity, new("IntelliTrac", "A1", null), ct);
                    else
                        device = await store.Resolve(identity, ct);
                    if (device == null) throw new InvalidDataException("Unknown or disabled A1 device.");
                }
                if (device.Identity != identity || await store.Resolve(identity, ct) != device)
                    throw new InvalidDataException("A1 identity or assignment changed.");

                if (packet.Position is { } point)
                {
                    var delta = (long)packet.Odometer - previous;
                    int distance = previous != 0 && point.Time > last && delta is > 0 and <= int.MaxValue
                        ? (int)delta : 0;
                    var saved = await store.SaveWithCount(device, [point with { DistanceMeters = distance }], ct, reception);
                    if (saved > 0 && point.Time > last && point.Time <= DateTimeOffset.UtcNow && point.Satellites > 0)
                    {
                        last = point.Time;
                        previous = packet.Odometer;
                    }
                }
                presence ??= await connections.ConnectedAsync(device.ModuleId, lifetime, reception);
                deadline.CancelAfter(TimeSpan.FromSeconds(10));
                await stream.WriteAsync(packet.Ack(), deadline.Token);
            }
        }
        finally { presence?.Dispose(); }
    }
}
