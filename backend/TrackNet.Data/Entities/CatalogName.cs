using System;
using System.Collections.Generic;

namespace TrackNet.Data.Entities;

public partial class CatalogName
{
    public int Id { get; set; }

    public string Locale { get; set; } = null!;

    public string Name { get; set; } = null!;

    public string? LocalizedName { get; set; }

    public virtual ICollection<Catalog> Catalogs { get; set; } = new List<Catalog>();
}
