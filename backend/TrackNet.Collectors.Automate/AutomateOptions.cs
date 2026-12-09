using Vitex.Automate;

namespace TrackNet.Collectors.Automate;

public sealed class AutomateOptions
{
    public string DeviceTimeZone { get; set; } = "";
    public string WireProfile { get; set; } = "V2p";
    public int RegistrationTimeoutSeconds { get; set; } = 30;
    public int FrameTimeoutSeconds { get; set; } = 5;
    public int SyncAdvanceSeconds { get; set; } = 5;
    public bool CloseAfterDisconnectStatus { get; set; } = true;
    public byte[] OutputControlModels { get; set; } = [];

    public AutomateSessionOptions SessionOptions()
    {
        if (string.IsNullOrWhiteSpace(DeviceTimeZone))
            throw new InvalidOperationException("Set Automate:DeviceTimeZone explicitly; the wire calendar has no zone.");
        if (RegistrationTimeoutSeconds is < 1 or > 300 || FrameTimeoutSeconds is < 1 or > 60
            || SyncAdvanceSeconds is < 1 or > 30)
            throw new InvalidOperationException("Invalid Automate timeouts.");
        if (OutputControlModels.Any(model => AutomateModels.Name(model).StartsWith("ВРД 0x", StringComparison.Ordinal)
            || model is 0 or 1))
            throw new InvalidOperationException("Output control requires explicit, known Automate model codes.");
        return new()
        {
            DeviceTimeZone = TimeZoneInfo.FindSystemTimeZoneById(DeviceTimeZone),
            Profile = WireProfile switch
            {
                "V2p" => AutomateWireProfile.V2p,
                "Specification" => AutomateWireProfile.Specification,
                _ => throw new InvalidOperationException("Automate:WireProfile must be V2p or Specification.")
            },
            RegistrationTimeout = TimeSpan.FromSeconds(RegistrationTimeoutSeconds),
            FrameTimeout = TimeSpan.FromSeconds(FrameTimeoutSeconds),
            SyncAdvance = TimeSpan.FromSeconds(SyncAdvanceSeconds),
            CloseAfterDisconnectStatus = CloseAfterDisconnectStatus
        };
    }
}
