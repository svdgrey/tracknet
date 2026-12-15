using System.Globalization;
using TrackNet.Gps;
using TrackNet.Gps.Messaging;
using Vitex.Automate;
using Vitex.Messages;

namespace TrackNet.Collectors.Automate;

public sealed class AutomateReceiver(IDeviceRegistry registry, AutomatePersistence persistence,
    DeviceMessageManager messages, CollectorConnections connections, AutomateOptions options,
    ILogger<AutomateReceiver> logger)
{
    public const string Protocol = "vitex-automate";

    public async Task Run(Stream stream, CancellationToken ct)
    {
        var sessionId = Guid.NewGuid().ToString("N")[..12];
        var settings = options.SessionOptions();
        await using var session = new AutomateSession(stream, settings);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var connected = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, session.Disconnected);
        GpsDevice? device = null;
        AutomateFrame? previousStatus = null;
        DevicePacket? previousPacket = null;
        logger.LogDebug("Automate {Session}: connected, profile {Profile}", sessionId, options.WireProfile);

        var receiving = session.RunAsync(Register, ReceiveStatus, lifetime.Token);
        var sending = Dispatch();
        try
        {
            var completed = await Task.WhenAny(receiving, sending);
            if (completed == sending && sending.IsCanceled && !ct.IsCancellationRequested)
                await receiving;
            else
                await completed;
        }
        catch (Exception error) when (error is not OperationCanceledException && error is not EndOfStreamException)
        {
            // No raw wire data or SIM identifiers in logs.
            logger.LogWarning("Automate {Session}, module {Module}: {Type}: {Reason}",
                sessionId, device?.ModuleId, error.GetType().Name, error.Message);
            throw;
        }
        finally
        {
            await connected.CancelAsync();
            await session.DisposeAsync();
            foreach (var task in new[] { receiving, sending })
                try { await task; } catch (Exception) { /* primary error handled above */ }
            logger.LogDebug("Automate {Session}, module {Module}: disconnected", sessionId, device?.ModuleId);
        }

        async Task<AutomateAuthorization?> Register(AutomateRegistration passport, CancellationToken token)
        {
            var serial = passport.SerialNumber.ToString(CultureInfo.InvariantCulture);
            var name = $"{passport.ModelName} {passport.HardwareVersion}";
            var identity = new GpsIdentity(IdentityKind.SerialNumber, serial, passport.Manufacturer, name);
            // Some firmware reports a 16-digit modem identity. Keep it in the raw passport,
            // but do not pass an IMEISV/padded value off as a validated 15-digit module IMEI.
            var imei = passport.Imei is { Length: 15 } ? passport.Imei : null;
            device = await registry.Register(identity, new(passport.Manufacturer, name,
                passport.FirmwareVersion.ToString(), serial, imei), token);
            if (device == null) return null;
            var key = CollectorMessaging.DeviceKey(Protocol, device.ModuleId);
            await persistence.Receive(device, AutomateMessages.Registration(key, passport, DateTimeOffset.UtcNow), settings.DeviceTimeZone, token);
            logger.LogInformation("Automate {Session}: registered module {Module}, model {Model}, firmware {Firmware}",
                sessionId, device.ModuleId, passport.ModelName, passport.FirmwareVersion);
            return new(key, AllowSetOutputs: options.OutputControlModels.Contains(passport.ModelCode));
        }

        async Task ReceiveStatus(AutomateFrame frame, AutomateStatus status, CancellationToken token)
        {
            var repeated = previousStatus?.Number == frame.Number && previousStatus.Data.AsSpan().SequenceEqual(frame.Data);
            var packet = repeated ? previousPacket! : AutomateMessages.Status(session.Authorization!.DeviceId,
                session.Registration!, frame, status, settings.DeviceTimeZone);
            await persistence.Receive(device!, packet, settings.DeviceTimeZone, token);
            previousStatus = frame with { Data = (byte[])frame.Data.Clone() };
            previousPacket = packet;
            logger.LogDebug("Automate {Session}, module {Module}: persisted STATUS {Number}, repeat {Repeat}, time valid {TimeValid}, disconnect {Disconnect}",
                sessionId, device!.ModuleId, frame.Number, repeated, status.TimeValid, status.DisconnectRequested);
            // SDK sends ACK only after this callback completes successfully.
        }

        async Task Dispatch()
        {
            await session.Registered.WaitAsync(connected.Token);
            using var presence = await connections.ConnectedAsync(device!.ModuleId, lifetime);
            await messages.RunConnected(new AuthorizedCommands(new AutomateCommandSession(session), device, registry), connected.Token);
        }
    }

    private sealed class AuthorizedCommands(IDeviceCommandSession inner, GpsDevice device, IDeviceRegistry registry) : IDeviceCommandSession
    {
        public string DeviceId => inner.DeviceId;
        public DeviceCapabilities Capabilities => inner.Capabilities;
        public async Task<DevicePacket> Execute(DevicePacket command, CancellationToken ct)
        {
            if (await registry.Resolve(device.Identity, ct) != device)
                throw new InvalidDataException("Automate command target is no longer authorized.");
            return await inner.Execute(command, ct);
        }
    }
}
