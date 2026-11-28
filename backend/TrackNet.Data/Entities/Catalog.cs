using System;
using System.Collections.Generic;

namespace TrackNet.Data.Entities;

public partial class Catalog
{
    public int Id { get; set; }

    public int CatalogNameId { get; set; }

    public string Value { get; set; } = null!;

    public virtual CatalogName CatalogName { get; set; } = null!;
}
