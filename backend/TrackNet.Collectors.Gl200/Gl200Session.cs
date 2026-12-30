using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using TrackNet.Gps;

namespace TrackNet.Collectors.Gl200;

public sealed class Gl200Session(IGpsStore store, CollectorConnections connections)
{
    public async Task Run(Stream stream, CancellationToken ct)
    {
        var reception = new GpsReception();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        ct = lifetime.Token;
        GpsDevice? device = null;
        IDisposable? presence = null;
        try
        {
            await foreach (var message in ReadFrames(stream, ct))
            {
                var packet = Gl200Packet.Parse(message); // Validate completely before registering or writing anything.
                var identity = new GpsIdentity(IdentityKind.Imei, packet.Imei);
                if (device != null && device.Identity != identity) throw new InvalidDataException("GL200 IMEI changed during connection.");
                if (device == null || packet.Passport)
                {
                    // A normal report must not replace hardware-qualified model details from an earlier GTVER.
                    var registered = await store.Register(identity, packet.Details, ct);
                    if (registered == null || (device != null && registered.ModuleId != device.ModuleId)) throw new InvalidDataException("GL200 device disabled or ambiguous.");
                    device = registered;
                }
                if (await store.Resolve(identity, ct) != device) throw new InvalidDataException("GL200 device assignment changed.");
                if (packet.Positions.Length > 0) await store.SaveWithCount(device, packet.Positions, ct, reception);
                presence ??= await connections.ConnectedAsync(device.ModuleId, lifetime, reception);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(30));
                await stream.WriteAsync(Encoding.ASCII.GetBytes(packet.Reply), deadline.Token);
            }
        }
        finally { presence?.Dispose(); }
    }

    public static async IAsyncEnumerable<string> ReadFrames(Stream stream, [EnumeratorCancellation] CancellationToken ct)
    {
        var buffer = new byte[1024]; var frame = new StringBuilder(); long started = 0;
        while (true)
        {
            var remaining = frame.Length == 0 ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(30) - Stopwatch.GetElapsedTime(started);
            if (remaining <= TimeSpan.Zero) throw new IOException("GL200 frame timeout.");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(remaining);
            var read = await stream.ReadAsync(buffer, deadline.Token);
            if (read == 0)
            {
                if (frame.Length != 0) throw new EndOfStreamException("Incomplete GL200 frame.");
                yield break;
            }
            for (var i = 0; i < read; i++)
            {
                var b = buffer[i];
                if (frame.Length == 0)
                {
                    if (b is 10 or 13) continue;
                    if (b != '+') throw new InvalidDataException("Invalid GL200 frame start.");
                    started = Stopwatch.GetTimestamp();
                }
                if (b < 32 || b > 126 || frame.Length >= Gl200Packet.MaxLength) throw new InvalidDataException("Invalid GL200 frame length/encoding.");
                frame.Append((char)b);
                if (b == '$') { var complete = frame.ToString(); frame.Clear(); yield return complete; }
            }
        }
    }
}
