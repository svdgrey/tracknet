namespace TrackNet.Data;

// Wire contract shared by the authenticated collector endpoint and the monitoring API.
public sealed record ModuleReception(int ModuleId, GpsIssue? GpsIssue);
public sealed record GpsIssue(string Code, string[] Reasons, int? IntervalSeconds, int SilenceSeconds,
    DateTime? DeviceTime = null, int ArchiveDays = 0);
