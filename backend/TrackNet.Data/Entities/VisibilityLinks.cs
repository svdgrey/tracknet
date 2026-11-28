namespace TrackNet.Data.Entities;

// The legacy tables have no unique constraints. Keep duplicates visible and disallow tracked writes.
public sealed class VehicleGroupLink
{
    public int VehicleId { get; set; }
    public int GroupId { get; set; }
}

public sealed class VehicleGroupVisibility
{
    public int VehicleGroupId { get; set; }
    public int UserId { get; set; }
}

public sealed class VehicleVisibility
{
    public int VehicleId { get; set; }
    public int UserId { get; set; }
}
