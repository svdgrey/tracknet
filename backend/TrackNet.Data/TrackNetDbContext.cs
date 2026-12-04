using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore;
using TrackNet.Data.Entities;

namespace TrackNet.Data;

public partial class TrackNetDbContext : DbContext
{
    public TrackNetDbContext(DbContextOptions<TrackNetDbContext> options)
        : base(options)
    {
    }

    public virtual DbSet<Catalog> Catalogs { get; set; }

    public virtual DbSet<CatalogName> CatalogNames { get; set; }

    public virtual DbSet<Geozone> Geozones { get; set; }

    public virtual DbSet<Image> Images { get; set; }

    public virtual DbSet<Module> Modules { get; set; }

    public virtual DbSet<Principal> Principals { get; set; }

    public virtual DbSet<Route> Routes { get; set; }

    public virtual DbSet<UserAuthority> UserAuthorities { get; set; }

    public virtual DbSet<UserGroup> UserGroups { get; set; }

    public virtual DbSet<Vehicle> Vehicles { get; set; }

    public virtual DbSet<VehicleGroup> VehicleGroups { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Catalog>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("catalog_pkey");

            entity.ToTable("catalog");

            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.CatalogNameId).HasColumnName("catalog_name_id");
            entity.Property(e => e.Value).HasColumnName("value");

            entity.HasOne(d => d.CatalogName).WithMany(p => p.Catalogs)
                .HasForeignKey(d => d.CatalogNameId)
                .HasConstraintName("catalog_catalog_name_fk");
        });

        modelBuilder.Entity<CatalogName>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("catalog_name_pkey");

            entity.ToTable("catalog_name");

            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.Locale).HasColumnName("locale");
            entity.Property(e => e.LocalizedName).HasColumnName("localized_name");
            entity.Property(e => e.Name).HasColumnName("name");
        });

        modelBuilder.Entity<Geozone>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("geozone_pkey");

            entity.ToTable("geozone");

            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.Name).HasColumnName("name");
            entity.Property(e => e.Shapes).HasColumnName("shapes");
        });

        modelBuilder.Entity<Image>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("images_pkey");

            entity.ToTable("images");

            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.Image1).HasColumnName("image");
            entity.Property(e => e.Name).HasColumnName("name");
        });

        modelBuilder.Entity<Module>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("module_pkey");

            entity.ToTable("module");
            entity.Property(e => e.AcceptData).HasColumnName("accept_data").HasDefaultValue(true);
            entity.Property(e => e.Manufacturer).HasColumnName("manufacturer").HasMaxLength(200);
            entity.Property(e => e.DeviceName).HasColumnName("device_name").HasMaxLength(200);

            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.Imei).HasColumnName("imei");
            entity.Property(e => e.SerialNo).HasColumnName("serial_no");
            entity.Property(e => e.State).HasColumnName("state");
            entity.Property(e => e.SwitchTime)
                .HasColumnType("timestamp without time zone")
                .HasColumnName("switch_time");
            entity.Property(e => e.Type).HasColumnName("type");
            entity.Property(e => e.UpdateTime)
                .HasColumnType("timestamp(0) without time zone")
                .HasColumnName("update_time");
            entity.Property(e => e.Version).HasColumnName("version");
        });

        modelBuilder.Entity<Principal>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("user_pkey");

            entity.ToTable("principal");

            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.AuthorityId).HasColumnName("authority_id");
            entity.Property(e => e.Avatar).HasColumnName("avatar");
            entity.Property(e => e.Email).HasColumnName("email");
            entity.Property(e => e.Enabled).HasColumnName("enabled");
            entity.Property(e => e.Firstname).HasColumnName("firstname");
            entity.Property(e => e.GroupId).HasColumnName("group_id");
            entity.Property(e => e.Lastname).HasColumnName("lastname");
            entity.Property(e => e.Password).HasColumnName("password");
            entity.Property(e => e.Username).HasColumnName("username");

            entity.HasOne(d => d.Authority).WithMany(p => p.Principals)
                .HasForeignKey(d => d.AuthorityId)
                .HasConstraintName("user_fk");

            entity.HasOne(d => d.Group).WithMany(p => p.Principals)
                .HasForeignKey(d => d.GroupId)
                .OnDelete(DeleteBehavior.SetNull)
                .HasConstraintName("principal_fk");
        });

        modelBuilder.Entity<Route>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("route_pkey");

            entity.ToTable("route");

            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.Data).HasColumnName("data");
            entity.Property(e => e.Name).HasColumnName("name");
        });

        modelBuilder.Entity<UserAuthority>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("user_authority_pkey");

            entity.ToTable("user_authority");

            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.Name).HasColumnName("name");
            entity.Property(e => e.UserId).HasColumnName("user_id");
        });

        modelBuilder.Entity<UserGroup>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("vehicle_group_pkey");

            entity.ToTable("user_group");

            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.Name).HasColumnName("name");
            entity.Property(e => e.Rights).HasColumnName("rights");
            entity.Property(e => e.System).HasColumnName("system");
            entity.Property(e => e.VehiclePattern).HasColumnName("vehicle_pattern");
        });

        modelBuilder.Entity<Vehicle>(entity =>
        {
            entity
                .HasNoKey()
                .ToTable("vehicle");

            entity.HasIndex(e => e.Id, "vehicle_id_key").IsUnique();

            entity.Property(e => e.AreaId).HasColumnName("area_id");
            entity.Property(e => e.AssembleYear).HasColumnName("assemble_year");
            entity.Property(e => e.BrandId).HasColumnName("brand_id");
            entity.Property(e => e.ColorId).HasColumnName("color_id");
            entity.Property(e => e.DeptId).HasColumnName("dept_id");
            entity.Property(e => e.Direction).HasColumnName("direction");
            entity.Property(e => e.DriverFullname).HasColumnName("driver_fullname");
            entity.Property(e => e.DriverPhone).HasColumnName("driver_phone");
            entity.Property(e => e.DriverWorkTime).HasColumnName("driver_work_time");
            entity.Property(e => e.Id)
                .HasDefaultValueSql("nextval('mobile_id_seq'::regclass)")
                .HasColumnName("id");
            entity.Property(e => e.ImageId).HasColumnName("image_id");
            entity.Property(e => e.ImageViewId).HasColumnName("image_view_id");
            entity.Property(e => e.ItNo).HasColumnName("it_no");
            entity.Property(e => e.LatestPosTime)
                .HasColumnType("timestamp(0) without time zone")
                .HasColumnName("latest_pos_time");
            entity.Property(e => e.Latitude).HasColumnName("latitude");
            entity.Property(e => e.LicenseNo).HasColumnName("license_no");
            entity.Property(e => e.Longitude).HasColumnName("longitude");
            entity.Property(e => e.ModuleId).HasColumnName("module_id");
            entity.Property(e => e.MotorcadeId).HasColumnName("motorcade_id");
            entity.Property(e => e.Name).HasColumnName("name");
            entity.Property(e => e.Notes).HasColumnName("notes");
            entity.Property(e => e.Speed).HasColumnName("speed");
            entity.Property(e => e.TypeId).HasColumnName("type_id");
            entity.Property(e => e.Vincode).HasColumnName("vincode");

            entity.HasOne(d => d.Area).WithMany()
                .HasForeignKey(d => d.AreaId)
                .OnDelete(DeleteBehavior.SetNull)
                .HasConstraintName("vehicle_area_fk");

            entity.HasOne(d => d.Brand).WithMany()
                .HasForeignKey(d => d.BrandId)
                .OnDelete(DeleteBehavior.SetNull)
                .HasConstraintName("vehicle_brand_fk");

            entity.HasOne(d => d.Color).WithMany()
                .HasForeignKey(d => d.ColorId)
                .OnDelete(DeleteBehavior.SetNull)
                .HasConstraintName("vehicle_color_fk");

            entity.HasOne(d => d.Dept).WithMany()
                .HasForeignKey(d => d.DeptId)
                .OnDelete(DeleteBehavior.SetNull)
                .HasConstraintName("vehicle_dept_fk");

            entity.HasOne(d => d.ImageView).WithMany()
                .HasForeignKey(d => d.ImageViewId)
                .OnDelete(DeleteBehavior.SetNull)
                .HasConstraintName("vehicle_fk");

            entity.HasOne(d => d.Motorcade).WithMany()
                .HasForeignKey(d => d.MotorcadeId)
                .OnDelete(DeleteBehavior.SetNull)
                .HasConstraintName("vehicle_motorcade_fk");

            entity.HasOne(d => d.Type).WithMany()
                .HasForeignKey(d => d.TypeId)
                .OnDelete(DeleteBehavior.SetNull)
                .HasConstraintName("vehicle_type_fk");
        });

        modelBuilder.Entity<VehicleGroup>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("vehicle_group_pkey1");

            entity.ToTable("vehicle_group");

            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.Name).HasColumnName("name");
        });

        OnModelCreatingPartial(modelBuilder);
    }

    partial void OnModelCreatingPartial(ModelBuilder modelBuilder);
}
