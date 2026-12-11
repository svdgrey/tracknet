using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using TrackNet.Gps;
using TrackNet.Gps.Messaging;
using Vitex.Messages;

namespace TrackNet.Collectors.VitexLegacy;
public sealed class LegacySession(IGpsStore store, CollectorConnections connections, ILogger<LegacySession>? logger = null, DeviceMessageManager? messages = null, LegacyHeartbeatOptions? heartbeatOptions = null)
{
    private readonly ILogger<LegacySession> log = logger ?? NullLogger<LegacySession>.Instance;

    public async Task Run(Stream stream,CancellationToken ct)
    {
        var connectionId = Guid.NewGuid().ToString("N")[..12];
        var stage = "read";
        LegacyPacket? currentPacket = null;
        log.LogDebug("Legacy {ConnectionId}: session started", connectionId);
        var reader = new LegacyFrameReader(stream, log, connectionId);
        var transactions = new LegacyTransactions(stream, log, connectionId);
        var answerWaitTime = (heartbeatOptions ?? new()).AnswerWaitTime;
        if (answerWaitTime <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(heartbeatOptions));
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(ct);
        IDisposable? presence=null; GpsDevice? device=null;
        var timeout=120;var syncSeconds=0;var configured=false;var requests=0;
        Task<LegacyPacket>? configurationRequest = null;
        Task? heartbeat = null;
        Task? commands = null;
        var lastReceived=DateTimeOffset.UtcNow;
        Task<LegacyPacket>? pending=null;
        uint? uid = null;
        var waiting = new List<LegacyPacket>();
        try
        {
            while(!ct.IsCancellationRequested)
            {
                stage = "read";
                pending ??= reader.Read(lifetime.Token);
                if(await Task.WhenAny(pending,Task.Delay(TimeSpan.FromSeconds(1),lifetime.Token))==pending)
                {
                    var packet=await pending;pending=null;
                    currentPacket = packet;
                    stage = "identity";
                    if (packet.Uid == 0)
                    {
                        if (!configured) continue; // A UID-less sync reply cannot register a device.
                    }
                    else
                    {
                        if (uid.HasValue && uid != packet.Uid) throw new InvalidDataException("Legacy UID changed during connection.");
                        uid = packet.Uid;
                    }
                    transactions.ObserveIncomingPacket(packet);
                    var matched = packet.Type == 0x0d ? transactions.Expects(packet) : transactions.TryComplete(packet);
                    // Once registered, a stale configuration response must not mutate the session.
                    if (configured && packet.Type == 0x0d && packet.Number <= 127 && !matched) continue;
                    if (packet.Type == 0x0d)
                    {
                        stage = "configuration";
                        var details = packet.DeviceDetails();
                        var identity = details.Imei == null
                            ? new GpsIdentity(IdentityKind.SerialNumber, details.SerialNumber!, details.Manufacturer, details.DeviceName)
                            : new GpsIdentity(IdentityKind.Imei, details.Imei);
                        if (device != null && device.Identity != identity) throw new InvalidDataException("Legacy identity changed during connection.");
                        stage = "register";
                        log.LogDebug("Legacy {ConnectionId}: registering UID {Uid}, identity kind {Kind}, device {DeviceName}, firmware {Firmware}",
                            connectionId, uid, identity.Kind, details.DeviceName, details.FirmwareVersion);
                        var resolved = await store.Register(identity, details, lifetime.Token);
                        if (resolved == null || (device != null && device.ModuleId != resolved.ModuleId))
                            throw new InvalidDataException("Disabled, ambiguous or changed legacy device.");
                        device = resolved;
                        var reportedWait = packet.AnswerWaitTime();
                        var reportedConfiguration = packet.Configuration();
                        if (configured && (reportedWait != answerWaitTime || reportedConfiguration.SyncSeconds != syncSeconds))
                            throw new InvalidDataException("Legacy synchronization timings changed; reconnect to apply them.");
                        answerWaitTime = reportedWait;
                        (timeout, syncSeconds) = reportedConfiguration; configured = true;
                        if (syncSeconds > 0 && answerWaitTime <= TimeSpan.Zero)
                            throw new InvalidDataException("Legacy TimeWait must be positive when synchronization is enabled.");
                        log.LogDebug("Legacy {ConnectionId}: registered UID {Uid}, module {ModuleId}, vehicle {VehicleId}, inactivity {TimeoutSeconds}s, sync {SyncSeconds}s, buffered {Buffered}",
                            connectionId, uid, device.ModuleId, device.VehicleId, timeout, syncSeconds, waiting.Count);
                        stage = "save-buffered";
                        if (waiting.Count > 0) await Save(waiting.Select(p => p.Position()).ToArray());
                        stage = "ack-buffered";
                        foreach (var held in waiting)
                            if (held.Number > 0x7f) await Acknowledge(held);
                        waiting.Clear();
                        presence ??= connections.Connected(device.ModuleId);
                        // Identity/registration and buffered persistence must succeed before a
                        // configuration command can be marked completed by its waiting worker.
                        transactions.TryComplete(packet);
                        if (heartbeat == null && syncSeconds > 0)
                            heartbeat = Watch(LegacyHeartbeat.Run(transactions, TimeSpan.FromSeconds(syncSeconds),
                                packet.Settings().SyncAnswerTimeout, lifetime.Token));
                        if (commands == null && messages != null)
                            commands = Watch(messages.RunConnected(new LegacyCommandSession(device, store, transactions, answerWaitTime), lifetime.Token));
                    }
                    else if (packet.Type == 0x12)
                    {
                        if (device == null)
                        {
                            if (waiting.Count >= 32) throw new InvalidDataException("Too many GPS packets before configuration.");
                            waiting.Add(packet); // Request configuration below; never ACK unpersisted GPS.
                            log.LogDebug("Legacy {ConnectionId}: buffered GPS UID {Uid}, packet {Number}, count {Count}; waiting for configuration, no GPS ACK yet",
                                connectionId, uid, packet.Number, waiting.Count);
                        }
                        else
                        {
                            stage = "resolve";
                            if (await store.Resolve(device.Identity, lifetime.Token) != device) throw new InvalidDataException("Device assignment changed.");
                            stage = "save";
                            await Save([packet.Position()]);
                        }
                    }
                    lastReceived=DateTimeOffset.UtcNow;
                    stage = "ack";
                    if(packet.Number>0x7f && packet.Type is not (0x00 or 0x07) && (packet.Type != 0x12 || device != null)) await Acknowledge(packet);
                }
                var now=DateTimeOffset.UtcNow;
                // With synchronization enabled, the heartbeat owns connection liveness.
                // Otherwise a distance-only device could be dropped before its first Sync.
                if((!configured || syncSeconds == 0) && (now-lastReceived).TotalSeconds>timeout)
                {
                    log.LogWarning("Legacy {ConnectionId}: UID {Uid}, inactivity timeout after {Seconds}s", connectionId, uid, timeout);
                    throw new IOException("Legacy device inactivity timeout.");
                }
                if(uid==null) continue;
                if (configurationRequest is { IsCompleted: true })
                {
                    try { await configurationRequest; }
                    catch (TimeoutException) when (!configured && requests < 4) { }
                    configurationRequest = null;
                }
                if (!configured && configurationRequest == null)
                {
                    if (requests++ >= 4) throw new IOException("Legacy device configuration timeout.");
                    stage = "query-configuration";
                    configurationRequest = transactions.SendAndWaitAsync(0x0c, ReadOnlyMemory<byte>.Empty,
                        0x0d, answerWaitTime, lifetime.Token);
                }
            }
        }
        catch (Exception) when (!ct.IsCancellationRequested && lifetime.IsCancellationRequested)
        {
            // Watch cancels reads in its finally block; its Task may not yet be marked
            // faulted when the read wakes. Await it before selecting the original error.
            foreach (var work in new[] { heartbeat, commands })
                if (work != null) try { await work; } catch (Exception) { }
            if (heartbeat?.IsFaulted == true) await heartbeat;
            if (commands?.IsFaulted == true) await commands;
            throw;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            log.LogDebug("Legacy {ConnectionId}: session cancelled by server at {Stage}", connectionId, stage);
            throw;
        }
        catch (Exception ex)
        {
            // Never include database exception text: it can contain connection details or row values.
            if (stage != "read" || ex is not (InvalidDataException or OperationCanceledException or IOException))
            {
                var reason = ex is InvalidDataException ? ex.Message
                    : ex is PostgresException databaseError ? $"PostgreSQL SQLSTATE {databaseError.SqlState}"
                    : ex.GetType().Name;
                log.LogWarning("Legacy {ConnectionId}: failed at {Stage}, UID {Uid}, packet {Number}, type {Type}, module {ModuleId}, vehicle {VehicleId}: {Reason}",
                    connectionId, stage, uid, currentPacket?.Number, currentPacket?.Type, device?.ModuleId, device?.VehicleId, reason);
            }
            log.LogDebug("Legacy {ConnectionId}: session ending at {Stage}, exception {ExceptionType}", connectionId, stage, ex.GetType().Name);
            throw;
        }
        finally
        {
            presence?.Dispose();lifetime.Cancel();transactions.Disconnect();
            foreach (var work in new Task?[] { configurationRequest, heartbeat, commands })
                if (work != null) try { await work; } catch (Exception) { /* Already surfaced by receive/watch; observe shutdown failures. */ }
            if(pending!=null) try{await pending;}catch(Exception ex) when(ex is IOException or OperationCanceledException or InvalidDataException){}
            log.LogDebug("Legacy {ConnectionId}: session closed, UID {Uid}, module {ModuleId}", connectionId, uid, device?.ModuleId);
        }

        async Task Watch(Task task)
        {
            try { await task; }
            catch
            {
                lifetime.Cancel();
                // Close the wire immediately; durable queue cleanup may take longer.
                await stream.DisposeAsync();
                throw;
            }
            finally { lifetime.Cancel(); }
        }

        async Task Save(GpsRecord[] records)
        {
            log.LogDebug("Legacy {ConnectionId}: processing {Count} GPS records, module {ModuleId}, vehicle {VehicleId}, UTC {From:O}..{To:O}",
                connectionId, records.Length, device!.ModuleId, device.VehicleId, records[0].Time, records[^1].Time);
            await store.Save(device, records, lifetime.Token);
            log.LogDebug("Legacy {ConnectionId}: GPS processing complete, result {Result}", connectionId,
                device.VehicleId.HasValue ? "committed (including any duplicates)" : "not stored: no vehicle assigned");
        }

        async Task Acknowledge(LegacyPacket packet)
        {
            await transactions.SendAcknowledgementAsync(packet, lifetime.Token);
            log.LogDebug("Legacy {ConnectionId}: sent ACK, UID {Uid}, packet {Number}, type 0x{Type:X2}",
                connectionId, packet.Uid, packet.Number, packet.Type);
        }
    }
    public static Task<LegacyPacket> Read(Stream stream,CancellationToken ct) =>
        new LegacyFrameReader(stream, NullLogger<LegacySession>.Instance, "standalone").Read(ct);
}
