using Vitex.Protocol;

namespace Vitex.Transport;

public sealed record RegisteredDevice(Registration Registration, Timeouts Timeouts, AuthorizationResult Result);
public static class DeviceRegistration
{
    /// <summary>The application authorizes and persists registration packet data before reporting Accepted.</summary>
    public static async Task<RegisteredDevice?> AcceptAsync(PacketConnection connection,
        Func<Registration, Packet, CancellationToken, Task<AuthorizationResult>> authorizeAndProcess,
        CancellationToken ct = default)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var packet = await connection.ReceiveAsync(TimeSpan.FromSeconds(30), deadline.Token);
        var registrations = packet.Blocks.Where(b => b.Type == 1).ToArray();
        if (packet.Flags.HasFlag(PacketFlags.Answer) || registrations.Length > 1) throw new ProtocolException(ProtocolError.InvalidBlock, "Invalid registration packet.");
        if (registrations.Length == 0)
        {
            await connection.SendAsync(packet.Reply([Blocks.Authorization(AuthorizationResult.MissingRegistration)]), TimeSpan.FromSeconds(30), deadline.Token); return null;
        }
        var registration = Blocks.ReadRegistration(registrations[0]);
        var times = packet.Blocks.Where(b => b.Type == 7).ToArray(); if (times.Length > 1) throw new ProtocolException(ProtocolError.InvalidBlock, "Duplicate timeouts.");
        var timeouts = times.Length == 0 ? new Timeouts() : Blocks.ReadTimeouts(times[0]);
        var result = await authorizeAndProcess(registration, packet, deadline.Token).WaitAsync(deadline.Token);
        var blocks = new List<Block>(); if (registration.Behavior.HasFlag(BehaviorFlags.NeedTime)) blocks.Add(Blocks.Time(DateTimeOffset.UtcNow));
        blocks.Add(Blocks.Authorization(result)); if (times.Length == 0) blocks.Add(Blocks.Timeouts(timeouts));
        await connection.SendAsync(packet.Reply(blocks), TimeSpan.FromSeconds(30), deadline.Token);
        return result is AuthorizationResult.Accepted or AuthorizationResult.AcceptedDataRejected ? new(registration, timeouts, result) : null;
    }
    public static SessionOptions Options(RegisteredDevice device) => new()
    {
        RequestTimeout = TimeSpan.FromSeconds(device.Timeouts.RequestSeconds), InactivityTimeout = TimeSpan.FromSeconds(device.Timeouts.InactivitySeconds),
        Online = device.Registration.Behavior.HasFlag(BehaviorFlags.Online), IncludeTime = device.Registration.Behavior.HasFlag(BehaviorFlags.NeedTime)
    };
}
