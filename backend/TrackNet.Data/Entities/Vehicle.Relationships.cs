namespace TrackNet.Data.Entities;

public partial class Vehicle
{
    // The FK on mobile is not inherited by PostgreSQL vehicle. This navigation is for reads;
    // callers must validate ModuleId before future writes.
    public virtual Module? Module { get; set; }
}
