using System;
using System.Collections.Generic;

namespace TrackNet.Data.Entities;

public partial class Route
{
    public int Id { get; set; }

    public string Name { get; set; } = null!;

    public string Data { get; set; } = null!;
}
