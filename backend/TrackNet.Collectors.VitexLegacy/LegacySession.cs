using System.Buffers.Binary;
using System.Globalization;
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
        try
        {
            while(!ct.IsCancellationRequested)
            {
                pending ??= Read(stream,lifetime.Token);
                if(await Task.WhenAny(pending,Task.Delay(TimeSpan.FromSeconds(1),lifetime.Token))==pending)
                {
                    var packet=await pending;pending=null;
                    var resolved=await store.Resolve(new(IdentityKind.SerialNumber,packet.Uid.ToString(CultureInfo.InvariantCulture)),ct);
                    if(resolved==null || (device!=null && device.ModuleId!=resolved.ModuleId)) throw new InvalidDataException("Unknown, disabled or changed legacy device.");
                    device=resolved;
                    presence ??= connections.Connected(device.ModuleId);
                    if(packet.Type==0x12) await store.Save(device,[packet.Position()],ct);
                    if(packet.Type==0x0d) { (timeout,syncSeconds)=packet.Configuration();configured=true; }
                    lastReceived=DateTimeOffset.UtcNow;
                    if(packet.Number>0x7f) await stream.WriteAsync(packet.Ack(),ct);
                }
                var now=DateTimeOffset.UtcNow;
                if((now-lastReceived).TotalSeconds>timeout) throw new IOException("Legacy device inactivity timeout.");
                if(device==null) continue;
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
