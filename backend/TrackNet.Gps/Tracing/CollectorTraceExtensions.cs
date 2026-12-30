using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace TrackNet.Gps.Tracing;

public static class CollectorTraceExtensions
{
    public static IServiceCollection AddDeviceTracing(this IServiceCollection services, string protocol,
        TraceWireFormat format, Func<byte[], bool, PacketInspection> inspect)
    {
        services.AddSingleton(new DeviceTraceHub(protocol, format, inspect));
        Decorate<IGpsStore>(services, inner => new TracedGpsStore(inner));
        Decorate<IDeviceRegistry>(services, inner => new TracedRegistry(inner));
        return services;
    }

    private static void Decorate<T>(IServiceCollection services, Func<T, T> wrap) where T : class
    {
        var descriptor = services.LastOrDefault(d => d.ServiceType == typeof(T));
        if (descriptor == null) return;
        services.Remove(descriptor);
        services.Add(new ServiceDescriptor(typeof(T), provider => wrap((T)(descriptor.ImplementationInstance
            ?? descriptor.ImplementationFactory?.Invoke(provider)
            ?? ActivatorUtilities.CreateInstance(provider, descriptor.ImplementationType!))), descriptor.Lifetime));
    }

    public static void MapDeviceTrace(this WebApplication app)
    {
        app.MapGet("/internal/trace/{id:int}", async (int id, HttpContext http, IConfiguration config, DeviceTraceHub hub) =>
        {
            var key = config["Connections:Key"];
            if (string.IsNullOrEmpty(key) || http.Request.Headers["X-Collector-Key"] != key)
            { http.Response.StatusCode = 401; return; }
            if (id <= 0) { http.Response.StatusCode = 400; return; }
            DeviceTraceHub.Subscription subscription;
            try { subscription = hub.Subscribe(id); }
            catch (InvalidOperationException) { http.Response.StatusCode = 429; return; }
            using (subscription)
            {
                http.Response.ContentType = "application/x-ndjson";
                http.Response.Headers.CacheControl = "no-store";
                http.Response.Headers["X-Accel-Buffering"] = "no";
                await http.Response.WriteAsync("\n", http.RequestAborted);
                await http.Response.Body.FlushAsync(http.RequestAborted);
                try
                {
                    using var heartbeat = new PeriodicTimer(TimeSpan.FromSeconds(5));
                    var tick = heartbeat.WaitForNextTickAsync(http.RequestAborted).AsTask();
                    var ready = subscription.Reader.WaitToReadAsync(http.RequestAborted).AsTask();
                    while (!http.RequestAborted.IsCancellationRequested)
                    {
                        await Task.WhenAny(tick, ready);
                        if (ready.IsCompleted)
                        {
                            if (!await ready) break;
                            while (subscription.Reader.TryRead(out var item))
                                await http.Response.WriteAsync(JsonSerializer.Serialize(item, DeviceTraceHub.Json) + "\n", http.RequestAborted);
                            ready = subscription.Reader.WaitToReadAsync(http.RequestAborted).AsTask();
                        }
                        if (tick.IsCompleted)
                        {
                            if (!await tick) break;
                            await http.Response.WriteAsync("\n", http.RequestAborted);
                            tick = heartbeat.WaitForNextTickAsync(http.RequestAborted).AsTask();
                        }
                        await http.Response.Body.FlushAsync(http.RequestAborted);
                    }
                }
                catch (Exception ex) when (ex is OperationCanceledException or IOException or System.Threading.Channels.ChannelClosedException)
                { http.Abort(); } // Consumer reconnects with a visible gap; never replay stale history.
            }
        });
    }

    public class TracedRegistry(IDeviceRegistry inner) : IDeviceRegistry
    {
        public async Task<GpsDevice?> Resolve(GpsIdentity identity, CancellationToken ct)
        {
            var device = await inner.Resolve(identity, ct);
            if (device != null) DeviceTraceContext.Identify(device.ModuleId);
            return device;
        }
        public async Task<GpsDevice?> Register(GpsIdentity identity, GpsDeviceDetails details, CancellationToken ct)
        {
            var device = await inner.Register(identity, details, ct);
            if (device != null)
            {
                DeviceTraceContext.Identify(device.ModuleId);
                DeviceTraceContext.Message("Реєстрацію прийнято", new { details, device.VehicleId });
            }
            return device;
        }
    }
    public sealed class TracedGpsStore(IGpsStore inner) : TracedRegistry(inner), IGpsStore
    {
        public Task Save(GpsDevice device, GpsRecord[] records, CancellationToken ct) =>
            SaveWithCount(device, records, ct);

        public async Task<int> SaveWithCount(GpsDevice device, GpsRecord[] records, CancellationToken ct, GpsReception? reception = null)
        {
            DeviceTraceContext.Identify(device.ModuleId);
            var count = await inner.SaveWithCount(device, records, ct, reception);
            if (count > 0 || device.VehicleId == null)
                DeviceTraceContext.Message(device.VehicleId == null ? "GPS прийнято без запису: транспорт не призначено" : $"GPS збережено: {count}",
                    new { count, device.VehicleId });
            return count;
        }
    }
}
