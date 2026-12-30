using TrackNet.Data;

namespace TrackNet.Gps;

// Per socket, including reports buffered before registration. Heartbeats and commands
// do not reset the GPS deadline. A replaced connection cannot update its successor.
public sealed class GpsReception(TimeProvider? timeProvider = null)
{
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private readonly object gate = new();
    private DateTimeOffset? configuredAt, lastPacket, lastFix;
    private DateTime? deviceTime;
    private int archiveDays;
    private bool delayedFix;
    private int moving, stopped;
    private bool? wasMoving;
    private string[] reasons = [];

    public void Configure(int movingSeconds, int stoppedSeconds)
    {
        lock (gate)
        {
            configuredAt ??= clock.GetUtcNow();
            moving = movingSeconds;
            stopped = stoppedSeconds;
        }
    }

    public void Observe(DateTimeOffset receivedAt, GpsRecord? fix, string[] rejection,
        DateTimeOffset packetTime, TimeZoneInfo zone)
    {
        lock (gate)
        {
            lastPacket = receivedAt;
            reasons = rejection;
            // Compare local calendar days at reception, not the browser date or last map position.
            deviceTime = packetTime.Year >= 2000 ? TimeZoneInfo.ConvertTime(packetTime, zone).DateTime : null;
            archiveDays = deviceTime.HasValue && receivedAt - packetTime > TimeSpan.FromSeconds(10)
                ? Math.Max(0, (TimeZoneInfo.ConvertTime(receivedAt, zone).Date - deviceTime.Value.Date).Days) : 0;
            // A delayed series can also belong to today. Repeated identical times
            // without progress are handled as a stale fix instead.
            var expected = fix?.Speed > 1 ? moving : stopped;
            delayedFix = fix != null && fix.Time != lastFix && expected > 0
                && (receivedAt - fix.Time).TotalSeconds > expected + 10;
            if (fix != null && (lastFix == null || fix.Time >= lastFix))
            {
                lastFix = fix.Time;
                wasMoving = fix.Speed > 1;
            }
        }
    }

    public GpsIssue? Snapshot()
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            var interval = wasMoving switch { true => moving, false => stopped, null => Math.Max(moving, stopped) };
            var silence = (int)Math.Max(0, (now - (lastPacket ?? configuredAt ?? now)).TotalSeconds);
            // Allow GSM jitter without waiting for the transport inactivity timeout.
            var deadline = interval + 10;
            if (interval > 0 && silence > deadline)
                return new("missing", reasons, interval, silence);
            if (reasons.Length != 0)
                return new("invalid", reasons, interval > 0 ? interval : null, silence, deviceTime, archiveDays);
            if (archiveDays > 0 || delayedFix)
                return new("archive", [], interval > 0 ? interval : null, silence, deviceTime, archiveDays);
            if (interval > 0 && lastFix.HasValue && (now - lastFix.Value).TotalSeconds > deadline)
                return new("stale", [], interval, silence, deviceTime);
            if (interval > 0 && lastPacket == null)
                return new("waiting", [], interval, silence);
            return null;
        }
    }
}
