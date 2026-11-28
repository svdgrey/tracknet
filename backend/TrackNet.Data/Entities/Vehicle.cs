using System;
using System.Collections.Generic;

namespace TrackNet.Data.Entities;

public partial class Vehicle
{
    public int Id { get; set; }

    public string Name { get; set; } = null!;

    public int? ModuleId { get; set; }

    public decimal? Latitude { get; set; }

    public decimal? Longitude { get; set; }

    public int? Direction { get; set; }

    public DateTime? LatestPosTime { get; set; }

    public int ImageId { get; set; }

    public string? Vincode { get; set; }

    public string? LicenseNo { get; set; }

    public string? AssembleYear { get; set; }

    public int? Speed { get; set; }

    public int? BrandId { get; set; }

    public int? TypeId { get; set; }

    public int? MotorcadeId { get; set; }

    public int? DeptId { get; set; }

    public int? AreaId { get; set; }

    public int? ColorId { get; set; }

    public string? DriverFullname { get; set; }

    public string? DriverPhone { get; set; }

    public string? DriverWorkTime { get; set; }

    public string? Notes { get; set; }

    public int? ImageViewId { get; set; }

    public string? ItNo { get; set; }

    public virtual Catalog? Area { get; set; }

    public virtual Catalog? Brand { get; set; }

    public virtual Catalog? Color { get; set; }

    public virtual Catalog? Dept { get; set; }

    public virtual Image? ImageView { get; set; }

    public virtual Catalog? Motorcade { get; set; }

    public virtual Catalog? Type { get; set; }
}
