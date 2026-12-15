namespace TrackNet.Collectors.VitexLegacy;

public sealed class LegacyHeartbeatOptions
{
    // Used only before the device supplies TimeWait in its configuration packet.
    public TimeSpan AnswerWaitTime { get; set; } = TimeSpan.FromSeconds(20);
}

public static class LegacyHeartbeat
{
    public static async Task Run(LegacyTransactions transactions, TimeSpan interval, CancellationToken ct)
    {
        if (interval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(interval));
        while (true)
        {
            var remaining = interval - transactions.TimeSinceLastSentPacket;
            if (remaining > TimeSpan.Zero)
            {
                await Task.Delay(remaining, ct);
                continue; // Recheck after any server writes during the delay.
            }
            // No reply is required. Bound only the transport write and space
            // successive probes even when the device stays completely silent.
            using (var write = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                write.CancelAfter(TimeSpan.FromSeconds(30));
                await transactions.SendSyncIfIdleAsync(interval, write.Token);
            }
        }
    }
}
