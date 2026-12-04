using System.Buffers.Binary;
using TrackNet.Gps;

namespace TrackNet.Collectors.VitexLegacy;
public sealed class LegacySession(IGpsStore store, CollectorConnections connections)
{
    public async Task Run(Stream stream,CancellationToken ct)
    {
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(ct);
        IDisposable? presence=null; GpsDevice? device=null;
        var timeout=120;var syncSeconds=0;var configured=false;var requests=0;byte sequence=0;
        var lastReceived=DateTimeOffset.UtcNow;var lastQuery=DateTimeOffset.MinValue;var lastSync=DateTimeOffset.UtcNow;
        Task<LegacyPacket>? pending=null;
        uint? uid = null;
        var waiting = new List<LegacyPacket>();
        try
        {
            while(!ct.IsCancellationRequested)
            {
                pending ??= Read(stream,lifetime.Token);
                if(await Task.WhenAny(pending,Task.Delay(TimeSpan.FromSeconds(1),lifetime.Token))==pending)
                {
                    var packet=await pending;pending=null;
                    if (uid.HasValue && uid != packet.Uid) throw new InvalidDataException("Legacy UID changed during connection.");
                    uid = packet.Uid;
                    if (packet.Type == 0x0d)
                    {
                        var details = packet.DeviceDetails();
                        var identity = details.Imei == null
                            ? new GpsIdentity(IdentityKind.SerialNumber, details.SerialNumber!, details.Manufacturer, details.DeviceName)
                            : new GpsIdentity(IdentityKind.Imei, details.Imei);
                        if (device != null && device.Identity != identity) throw new InvalidDataException("Legacy identity changed during connection.");
                        var resolved = await store.Register(identity, details, ct);
                        if (resolved == null || (device != null && device.ModuleId != resolved.ModuleId))
                            throw new InvalidDataException("Disabled, ambiguous or changed legacy device.");
                        device = resolved;
                        (timeout, syncSeconds) = packet.Configuration(); configured = true;
                        if (waiting.Count > 0) await store.Save(device, waiting.Select(p => p.Position()).ToArray(), ct);
                        foreach (var held in waiting)
                            if (held.Number > 0x7f) await stream.WriteAsync(held.Ack(), ct);
                        waiting.Clear();
                        presence ??= connections.Connected(device.ModuleId);
                    }
                    else if (packet.Type == 0x12)
                    {
                        if (device == null)
                        {
                            if (waiting.Count >= 32) throw new InvalidDataException("Too many GPS packets before configuration.");
                            waiting.Add(packet); // Request configuration below; never ACK unpersisted GPS.
                        }
                        else
                        {
                            if (await store.Resolve(device.Identity, ct) != device) throw new InvalidDataException("Device assignment changed.");
                            await store.Save(device, [packet.Position()], ct);
                        }
                    }
                    lastReceived=DateTimeOffset.UtcNow;
                    if(packet.Number>0x7f && (packet.Type != 0x12 || device != null)) await stream.WriteAsync(packet.Ack(),ct);
                }
                var now=DateTimeOffset.UtcNow;
                if((now-lastReceived).TotalSeconds>timeout) throw new IOException("Legacy device inactivity timeout.");
                if(uid==null) continue;
                if(!configured && (now-lastQuery).TotalSeconds>=30)
                {
                    if(requests++>=4) throw new IOException("Legacy device configuration timeout.");
                    sequence=(byte)(sequence%127+1);
                    await stream.WriteAsync(LegacyPacket.Frame(sequence,0x0c,[]),ct);lastQuery=now;
                }
                if(configured && syncSeconds>0 && (now-lastSync).TotalSeconds>=syncSeconds)
                {
                    sequence=(byte)(sequence%127+1);
                    await stream.WriteAsync(LegacyPacket.Frame(sequence,2,[]),ct);lastSync=now;
                }
            }
        }
        finally
        {
            presence?.Dispose();lifetime.Cancel();
            if(pending!=null) try{await pending;}catch(Exception ex) when(ex is IOException or OperationCanceledException or InvalidDataException){}
        }
    }
    public static async Task<LegacyPacket> Read(Stream stream,CancellationToken ct)
    {
        var header=new byte[3];await stream.ReadExactlyAsync(header.AsMemory(0,1),ct);
        if(header[0]!=0xd7) throw new InvalidDataException("Invalid legacy frame marker.");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(TimeSpan.FromSeconds(5));
        await stream.ReadExactlyAsync(header.AsMemory(1),deadline.Token);
        var size=BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(1));
        if(size<8 || size>LegacyPacket.MaxBody) throw new InvalidDataException("Invalid legacy frame length.");
        var body=new byte[size];await stream.ReadExactlyAsync(body,deadline.Token);return LegacyPacket.Decode(body);
    }
}
