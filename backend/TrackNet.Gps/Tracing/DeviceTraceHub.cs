using System.Text.Json;
using System.Threading.Channels;

namespace TrackNet.Gps.Tracing;

public sealed record DeviceTraceEvent(DateTimeOffset Time, int ModuleId, string Protocol,
    string Connection, string Direction, string Summary, JsonElement Packet);
public sealed record PacketInspection(string Summary, object? Fields);
public enum TraceWireFormat { Legacy, Proto2, Automate, AutomateSpecification, Teltonika, Gl200, ITrackA1 }

/// <summary>Live subscribers only. No replay, database writes, files or logging of packets.</summary>
public sealed class DeviceTraceHub(string protocol, TraceWireFormat format,
    Func<byte[], bool, PacketInspection> inspect)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public const int MaxEventBytes = 512 * 1024;
    private readonly object gate = new();
    private readonly HashSet<Subscription> subscribers = [];
    public bool Watching(int? moduleId) { lock (gate) return subscribers.Any(s => moduleId == null || s.ModuleId == moduleId); }

    public Subscription Subscribe(int moduleId)
    {
        lock (gate)
        {
            if (subscribers.Count >= 32) throw new InvalidOperationException("Too many live trace windows.");
            var subscription = new Subscription(this, moduleId);
            subscribers.Add(subscription);
            return subscription;
        }
    }

    internal void Publish(DeviceTraceEvent item)
    {
        lock (gate)
            foreach (var subscriber in subscribers.Where(s => s.ModuleId == item.ModuleId))
                if (!subscriber.Queue.Writer.TryWrite(item))
                    subscriber.Queue.Writer.TryComplete(new IOException("Trace overflow; packets were missed. Reconnect."));
    }

    public async Task Run(Stream stream, Func<Stream, CancellationToken, Task> run, CancellationToken ct)
    {
        var previous = DeviceTraceContext.Current.Value;
        var context = new DeviceTraceContext(this, protocol, inspect);
        DeviceTraceContext.Current.Value = context;
        using var wire = new DeviceTraceStream(stream, format, context);
        try { await run(wire, ct); }
        catch (Exception error)
        {
            context.Note("Помилка сесії", new { error = error.GetType().Name, error.Message });
            throw;
        }
        finally
        {
            wire.Finish();
            context.Note("З’єднання закрито", new { reason = ct.IsCancellationRequested ? "cancelled" : "disconnected" });
            DeviceTraceContext.Current.Value = previous;
        }
    }

    public sealed class Subscription : IDisposable
    {
        private readonly DeviceTraceHub owner;
        internal readonly Channel<DeviceTraceEvent> Queue = Channel.CreateBounded<DeviceTraceEvent>(
            new BoundedChannelOptions(8) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true, AllowSynchronousContinuations = false });
        internal int ModuleId { get; }
        internal Subscription(DeviceTraceHub owner, int moduleId) { this.owner = owner; ModuleId = moduleId; }
        public ChannelReader<DeviceTraceEvent> Reader => Queue.Reader;
        public void Dispose() { lock (owner.gate) { owner.subscribers.Remove(this); Queue.Writer.TryComplete(); } }
    }
}

/// <summary>Identity survives while a TCP session is open; packets do not.</summary>
public sealed class DeviceTraceContext(DeviceTraceHub hub, string protocol, Func<byte[], bool, PacketInspection> inspect)
{
    internal static readonly AsyncLocal<DeviceTraceContext?> Current = new();
    private readonly object gate = new();
    private readonly string connection = Guid.NewGuid().ToString("N")[..12];
    // Registration bytes may arrive before the registry knows the module ID.
    // Keep only a small transient prefix, only while someone is watching a trace.
    private readonly List<(DateTimeOffset time, string direction, string summary, JsonElement packet)> pending = [];
    private int pendingBytes;
    private int pendingDropped;
    private int? moduleId;
    public static void Identify(int id) => Current.Value?.Bind(id);
    public static void Message(string summary, object packet) => Current.Value?.Note(summary, packet);

    private void Bind(int id)
    {
        lock (gate)
        {
            if (moduleId == id) return;
            moduleId = id;
            foreach (var item in pending) hub.Publish(new(item.time, id, protocol, connection, item.direction, item.summary, item.packet));
            pending.Clear(); pendingBytes = 0;
            if (pendingDropped > 0) Note("Частину пакетів до ідентифікації пропущено", new { dropped = pendingDropped });
            pendingDropped = 0;
            Note("Модуль ідентифіковано", new { moduleId = id });
        }
    }

    public void Packet(byte[] bytes, bool incoming, string? framingError = null)
    {
        lock (gate)
        {
            if (!hub.Watching(moduleId)) return;
            PacketInspection view;
            string? decodeError = framingError;
            try { view = framingError == null ? inspect(bytes, incoming) : new("Помилка кадру", null); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            { view = new("Пакет не розібрано", null); decodeError = ex.Message; }
            JsonElement? fields = null;
            try { fields = JsonSerializer.SerializeToElement(view.Fields, DeviceTraceHub.Json); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { decodeError = $"Cannot represent decoded fields: {ex.Message}"; }
            Emit(incoming ? "rx" : "tx", view.Summary, new
            {
                byteCount = bytes.Length, rawHex = Convert.ToHexString(bytes), fields,
                error = decodeError, transport = incoming ? "received" : "written-to-socket"
            });
        }
    }

    public void Note(string summary, object packet) { lock (gate) if (hub.Watching(moduleId)) Emit("event", summary, packet); }
    private void Emit(string direction, string summary, object packet)
    {
        JsonElement json;
        try { json = JsonSerializer.SerializeToElement(packet, DeviceTraceHub.Json); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { json = JsonSerializer.SerializeToElement(new { traceError = ex.Message }); }
        var bytes = System.Text.Encoding.UTF8.GetByteCount(json.GetRawText());
        if (bytes > DeviceTraceHub.MaxEventBytes - 2048)
        {
            summary = "Пакет перевищує ліміт вікна трасування";
            json = JsonSerializer.SerializeToElement(new { omittedBytes = bytes });
        }
        var time = DateTimeOffset.UtcNow;
        if (moduleId is int id) hub.Publish(new(time, id, protocol, connection, direction, summary, json));
        else if (pending.Count < 16 && pendingBytes + bytes <= DeviceTraceHub.MaxEventBytes)
        { pending.Add((time, direction, summary, json)); pendingBytes += bytes; }
        else pendingDropped++;
    }
}
