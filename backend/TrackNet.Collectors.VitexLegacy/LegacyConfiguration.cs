namespace TrackNet.Collectors.VitexLegacy;

/// <summary>Device settings, with explicit units. Transmission triggers are implemented by the device.</summary>
public sealed record LegacyConfiguration(int TimeWaitSeconds, int TimeSendSeconds, int TimeStopSendSeconds,
    int TimeSyncMinutes, int SendDistanceMeters)
{
    // Network grace for the liveness probe; ordinary command deadlines stay unchanged.
    public TimeSpan SyncAnswerTimeout => TimeSpan.FromSeconds(TimeWaitSeconds + 5);

    // Preserve the old GPS inactivity margin; this is NOT a request/command timeout.
    public int PositionInactivitySeconds => Math.Max(TimeSendSeconds, TimeStopSendSeconds) + 60;

    // Send before the device's idle limit, using the established legacy safety margin.
    public int SyncAfterIdleSeconds => TimeSyncMinutes == 0 ? 0 : Math.Max(30, (TimeSyncMinutes - 1) * 60);
}
