namespace TrackNet.Collectors.VitexLegacy;

/// <summary>Device settings, with explicit units. Transmission triggers are implemented by the device.</summary>
public sealed record LegacyConfiguration(int TimeWaitSeconds, int TimeSendSeconds, int TimeStopSendSeconds,
    int TimeSyncMinutes, int SendDistanceMeters)
{
    public int PositionInactivitySeconds
    {
        get
        {
            var interval = Math.Max(TimeSendSeconds, TimeStopSendSeconds);
            // Fall back to the full tracker timeout, without the outbound GSM allowance.
            if (interval == 0) interval = TimeSyncMinutes * 60;
            return interval == 0 ? 0 : interval + 30;
        }
    }

    public int SyncAfterIdleSeconds => SyncDelaySeconds(TimeSyncMinutes * 60);

    // Leave time for GSM delivery without turning a short interval into a zero-delay loop.
    public static int SyncDelaySeconds(int timeoutSeconds) =>
        timeoutSeconds > 10 ? timeoutSeconds - 10 : timeoutSeconds;
}
