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
            var remaining = interval - transactions.IdleTime;
            if (remaining > TimeSpan.Zero)
            {
                await Task.Delay(remaining, ct);
                continue; // Traffic during the delay postpones synchronization.
            }
            // Once sent, ONLY its matching reply completes this request. GPS activity
            // affects the next idle deadline, never the current request's answer deadline.
            await transactions.SendAndWaitAsync(0x02, ReadOnlyMemory<byte>.Empty, 0x00, answerWaitTime, ct, alternativeType: 0x07);
        }
    }
}
