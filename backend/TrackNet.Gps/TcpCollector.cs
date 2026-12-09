using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace TrackNet.Gps;

public sealed class TcpCollector(IPAddress address, int port, Func<Stream,CancellationToken,Task> session,
    ILogger<TcpCollector> logger, string protocol = "GPS", Tracing.DeviceTraceHub? trace = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var listener = new TcpListener(address, port); listener.Start(128);
        using var slots = new SemaphoreSlim(128); var active = new ConcurrentDictionary<int,Task>(); var sequence = 0;
        logger.LogInformation("{Protocol} receiver listening on {Address}:{Port}", protocol, address, port);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await slots.WaitAsync(stoppingToken);
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(stoppingToken); } catch { slots.Release(); throw; }
                var id = Interlocked.Increment(ref sequence);
                var task = Process(client, stoppingToken); active[id] = task;
                _ = task.ContinueWith(completed => { active.TryRemove(id, out _); slots.Release(); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally { listener.Stop(); await Task.WhenAll(active.Values); }
    }
    private async Task Process(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                if (trace == null) await session(client.GetStream(), ct);
                else await trace.Run(client.GetStream(), session, ct);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException) { logger.LogDebug("{Protocol} session closed: {Type}", protocol, ex.GetType().Name); }
            catch (Exception ex) { logger.LogWarning("{Protocol} batch rejected ({Type}); no acknowledgement sent", protocol, ex.GetType().Name); }
        }
    }
}
