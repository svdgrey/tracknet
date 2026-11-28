using System;
using System.Collections.Generic;

namespace TrackNet.Data.Entities;

public partial class Principal
{
    public int Id { get; set; }

    public string Username { get; set; } = null!;

    public string Password { get; set; } = null!;

    public string Firstname { get; set; } = null!;

    public string Lastname { get; set; } = null!;

    public string Email { get; set; } = null!;

    public bool Enabled { get; set; }

    public int AuthorityId { get; set; }

    public byte[]? Avatar { get; set; }

    public int? GroupId { get; set; }

    public virtual UserAuthority Authority { get; set; } = null!;

    public virtual UserGroup? Group { get; set; }
}
