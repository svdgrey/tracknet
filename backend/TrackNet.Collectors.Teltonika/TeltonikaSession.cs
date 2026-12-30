using System.Buffers.Binary;
using System.Text;

using TrackNet.Gps;

namespace TrackNet.Collectors.Teltonika;

public sealed class TeltonikaSession(IGpsStore store, CollectorConnections? connections = null)
{
    private readonly CollectorConnections registry = connections ?? new();

    public async Task Run(Stream stream, CancellationToken ct)
    {
        var reception = new GpsReception();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        ct = lifetime.Token;
        var length = new byte[2]; await Read(stream, length, ct);
        if (BinaryPrimitives.ReadUInt16BigEndian(length) != 15) { await stream.WriteAsync(new byte[] { 0 }, ct); return; }
        var identity = new byte[15]; await Read(stream, identity, ct);
        if (identity.Any(b => b is < (byte)'0' or > (byte)'9')) { await stream.WriteAsync(new byte[] { 0 }, ct); return; }
        var imei = Encoding.ASCII.GetString(identity);
        var accepted = await store.Register(new GpsIdentity(IdentityKind.Imei, imei), new("Teltonika", null, null, Imei: imei), ct); await stream.WriteAsync(new byte[] { accepted != null ? (byte)1 : (byte)0 }, ct);
        if (accepted == null) return;
        using var presence = await registry.ConnectedAsync(accepted.ModuleId, lifetime, reception);
        while (!ct.IsCancellationRequested)
        {
            var header = new byte[8]; await Read(stream, header, ct);
            var size = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4));
            if (BinaryPrimitives.ReadUInt32BigEndian(header) != 0 || size is < 3 or > Codec8.MaxPayload) throw new InvalidDataException("Invalid frame header.");
            var body = new byte[(int)size + 4]; await Read(stream, body, ct);
            var records = Codec8.Decode(body.AsSpan(0, (int)size), BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan((int)size)));
            // Never acknowledge a batch before the transaction commits. Retries are deduplicated by the store.
            await store.SaveWithCount(accepted, records, ct, reception);
            var reply = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(reply, records.Length); await stream.WriteAsync(reply, ct);
        }
    }
    private static async Task Read(Stream stream, Memory<byte> buffer, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(60));
        await stream.ReadExactlyAsync(buffer, deadline.Token);
    }
}
