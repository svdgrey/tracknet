using System;
using System.Collections.Generic;

namespace TrackNet.Data.Entities;

public partial class UserGroup
{
    public int Id { get; set; }

    public string Name { get; set; } = null!;

    public bool System { get; set; }

    public string Rights { get; set; } = null!;

    public string? VehiclePattern { get; set; }

    public virtual ICollection<Principal> Principals { get; set; } = new List<Principal>();
}
