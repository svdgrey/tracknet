namespace TrackNet.Collectors.VitexLegacy;

public sealed class LegacyHeartbeatOptions
{
    // Used only before the device supplies TimeWait in its configuration packet.
    public TimeSpan AnswerWaitTime { get; set; } = TimeSpan.FromSeconds(20);
}

public static class LegacyHeartbeat
{
    public static async Task Run(LegacyTransactions transactions, TimeSpan interval, TimeSpan answerWaitTime, CancellationToken ct)
    {
        if (interval <= TimeSpan.Zero || answerWaitTime <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(interval));
        while (true)
        {
            var remaining = interval - transactions.TimeSinceLastIncomingPacket;
            if (remaining > TimeSpan.Zero)
            {
                await Task.Delay(remaining, ct);
                continue; // Only validated incoming packets postpone synchronization.
            }
            // Any validated incoming packet proves the connection is alive, even if
            // it is not a Sync ACK. The next probe waits for a new receive-idle interval.
            await transactions.SendAndWaitAsync(0x02, ReadOnlyMemory<byte>.Empty, 0x00, answerWaitTime, ct,
                alternativeType: 0x07, acceptIncomingActivity: true);
        }
    }
}
