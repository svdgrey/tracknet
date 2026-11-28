using Microsoft.EntityFrameworkCore;
using TrackNet.Data.Entities;

namespace TrackNet.Data;

public partial class TrackNetDbContext
{
    public DbSet<VehicleGroupLink> VehicleGroupLinks => Set<VehicleGroupLink>();
    public DbSet<VehicleGroupVisibility> VehicleGroupVisibilities => Set<VehicleGroupVisibility>();
    public DbSet<VehicleVisibility> VehicleVisibilities => Set<VehicleVisibility>();

    partial void OnModelCreatingPartial(ModelBuilder modelBuilder)
    {
        var vehicle = modelBuilder.Entity<Vehicle>();
        // vehicle_id_key guarantees uniqueness; no PostgreSQL PK or CLR inheritance is introduced.
        vehicle.HasKey(e => e.Id);
        vehicle.HasOne(e => e.Module).WithMany().HasForeignKey(e => e.ModuleId)
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<VehicleGroupLink>(entity =>
        {
            entity.HasNoKey();
            entity.ToTable("vehicle_group_link");
            entity.Property(e => e.VehicleId).HasColumnName("vehicle_id");
            entity.Property(e => e.GroupId).HasColumnName("group_id");
        });
        modelBuilder.Entity<VehicleGroupVisibility>(entity =>
        {
            entity.HasNoKey();
            entity.ToTable("vehicle_group_visibility");
            entity.Property(e => e.VehicleGroupId).HasColumnName("vehicle_group_id");
            entity.Property(e => e.UserId).HasColumnName("user_id");
        });
        modelBuilder.Entity<VehicleVisibility>(entity =>
        {
            entity.HasNoKey();
            entity.ToTable("vehicle_visibility");
            entity.Property(e => e.VehicleId).HasColumnName("vehicle_id");
            entity.Property(e => e.UserId).HasColumnName("user_id");
        });

        // Preserve serial sequences (vehicle shares mobile_id_seq), not new identity columns.
        foreach (var entity in modelBuilder.Model.GetEntityTypes().ToArray())
        {
            var table = entity.GetTableName()!;
            var configuration = modelBuilder.Entity(entity.ClrType);
            configuration.ToTable(table, "public", mapping => mapping.ExcludeFromMigrations());
            if (entity.FindProperty("Id") is not null)
                configuration.Property("Id").ValueGeneratedOnAdd()
                    .HasDefaultValueSql($"nextval('public.{(table == "vehicle" ? "mobile" : table)}_id_seq'::regclass)");
        }
    }
}
