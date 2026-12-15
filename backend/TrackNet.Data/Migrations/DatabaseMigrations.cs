namespace TrackNet.Data.Migrations;

/// <summary>Append migrations here; never edit an already published migration.</summary>
public static class DatabaseMigrations
{
    public static IReadOnlyList<DatabaseMigration> All { get; } = Array.AsReadOnly(new[]
    {
        Read(1, "module-device-details"),
        Read(2, "module-accept-data"),
        Read(3, "gps-io"),
        Read(4, "fuel-calibration"),
        Read(5, "report-jobs"),
        Read(6, "server-sessions"),
        Read(7, "device-messaging"),
        Read(8, "local-identity"),
        Read(9, "api-keys"),
        Read(10, "independent-keys")
    });

    public static int CurrentVersion => All[^1].Version;

    private static DatabaseMigration Read(int version, string name)
    {
        var resource = $"TrackNet.Data.Migrations.{name}.sql";
        using var stream = typeof(DatabaseMigrations).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Missing database migration resource: {resource}");
        using var reader = new StreamReader(stream);
        return new(version, name, reader.ReadToEnd());
    }
}
