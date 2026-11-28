using System;
using System.Collections.Generic;

namespace TrackNet.Data.Entities;

public partial class Geozone
{
    public int Id { get; set; }

    public string Name { get; set; } = null!;

    public string Shapes { get; set; } = null!;
}
