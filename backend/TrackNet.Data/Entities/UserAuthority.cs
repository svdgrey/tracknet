using System;
using System.Collections.Generic;

namespace TrackNet.Data.Entities;

public partial class UserAuthority
{
    public int Id { get; set; }

    public string Name { get; set; } = null!;

    public int? UserId { get; set; }

    public virtual ICollection<Principal> Principals { get; set; } = new List<Principal>();
}
