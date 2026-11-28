using System;
using System.Collections.Generic;

namespace TrackNet.Data.Entities;

public partial class Image
{
    public int Id { get; set; }

    public string Name { get; set; } = null!;

    public byte[] Image1 { get; set; } = null!;
}
