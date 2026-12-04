using System;
using System.Collections.Generic;

namespace TrackNet.Data.Entities;

public partial class Module
{
    public bool AcceptData { get; set; } = true;

    public string? Manufacturer { get; set; }

    public string? DeviceName { get; set; }

    public int Id { get; set; }

    public bool State { get; set; }

    public DateTime? SwitchTime { get; set; }

    public string? Version { get; set; }

    public string? SerialNo { get; set; }

    public string? Imei { get; set; }

    public DateTime? UpdateTime { get; set; }

    public decimal? Type { get; set; }
}
