using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Aspire.Hosting.ApplicationModel;

var builder = DistributedApplication.CreateBuilder(args);
var api = builder.AddDotnetProject("api", "../TrackNet.Api/TrackNet.Api.csproj", options => options.LaunchProfileName = "http")
    .WithHttpHealthCheck("/alive")
    .WithEnvironment("Authentication__CookieName", builder.Configuration["Database:Name"] is string databaseName ? "tracknet-session-" + databaseName : "tracknet-session");

if (builder.Configuration.GetValue<bool>("Routing:UseContainer"))
{
    var data = Path.GetFullPath(builder.Configuration["Routing:DataDirectory"] ?? Path.Combine(builder.AppHostDirectory, "../../.local/osrm"));
    if (!File.Exists(Path.Combine(data, "kyiv.osrm.partition")) || !File.Exists(Path.Combine(data, "kyiv.osrm.cells")) || !File.Exists(Path.Combine(data, "kyiv.osrm.mldgr")))
        throw new InvalidOperationException("Prepare OSRM data first: scripts/Prepare-Osrm.ps1.");
    var osrm = builder.AddContainer("osrm", "ghcr.io/project-osrm/osrm-backend", "v6.0.0")
        .WithBindMount(data, "/data", isReadOnly: true)
        .WithArgs("osrm-routed", "--algorithm", "mld", "--max-viaroute-size", "100", "/data/kyiv.osrm")
        .WithHttpEndpoint(targetPort: 5000);
    api.WithEnvironment("Routing__BaseUrl", osrm.GetEndpoint("http")).WaitFor(osrm);
}
else if (!string.IsNullOrWhiteSpace(builder.Configuration["Routing:BaseUrl"]))
    api.WithEnvironment("Routing__BaseUrl", builder.Configuration["Routing:BaseUrl"]!);

if (builder.Configuration.GetValue<bool>("Geocoding:UseContainer"))
{
    var pbf = Path.GetFullPath(builder.Configuration["Geocoding:PbfPath"] ?? Path.Combine(builder.AppHostDirectory, "../../.local/osrm/kyiv.osm.pbf"));
    if (!File.Exists(pbf)) throw new InvalidOperationException("Set Geocoding:PbfPath to a local OSM PBF file (the OSRM Kyiv extract can be reused).");
    var password = builder.AddParameter("geocoding-db-password", new GenerateParameterDefault { MinLength = 32, Special = false }, secret: true, persist: true);
    var geocoder = builder.AddContainer("nominatim", "mediagis/nominatim", "5.3")
        .WithBindMount(pbf, "/data/region.osm.pbf", isReadOnly: true)
        .WithVolume(builder.Configuration["Geocoding:VolumeName"] ?? "tracknet-nominatim-5-3-data", "/var/lib/postgresql/16/main")
        .WithEnvironment("PBF_PATH", "/data/region.osm.pbf")
        .WithEnvironment("NOMINATIM_PASSWORD", password)
        .WithEnvironment("THREADS", "2")
        .WithEnvironment("GUNICORN_WORKERS", "2")
        .WithEnvironment("POSTGRES_SHARED_BUFFERS", "256MB")
        .WithEnvironment("POSTGRES_MAINTENANCE_WORK_MEM", "256MB")
        .WithEnvironment("POSTGRES_AUTOVACUUM_WORK_MEM", "128MB")
        .WithEnvironment("POSTGRES_WORK_MEM", "16MB")
        .WithEnvironment("POSTGRES_EFFECTIVE_CACHE_SIZE", "1GB")
        .WithEnvironment("UPDATE_MODE", "none")
        .WithEnvironment("NOMINATIM_SERVE_DEBUG_OUTPUT", "no")
        .WithHttpEndpoint(targetPort: 8080)
        .WithHttpHealthCheck("/status?format=json");
    // Imports can take minutes. The rest of TrackNet remains available while the service starts.
    api.WithEnvironment("Geocoding__BaseUrl", geocoder.GetEndpoint("http"));
}
else if (!string.IsNullOrWhiteSpace(builder.Configuration["Geocoding:BaseUrl"]))
    api.WithEnvironment("Geocoding__BaseUrl", builder.Configuration["Geocoding:BaseUrl"]!);

// Local identity provider. Production uses an externally configured HTTPS OIDC provider.
if (builder.Environment.IsDevelopment() && builder.Configuration.GetValue("Identity:UseContainer", true))
{
    var adminPassword = builder.AddParameter("identity-admin-password", new GenerateParameterDefault { MinLength = 32, Special = false }, secret: true, persist: true);
    var clientSecret = builder.AddParameter("identity-client-secret", new GenerateParameterDefault { MinLength = 32, Special = false }, secret: true, persist: true);
    var managementSecret = builder.AddParameter("identity-management-secret", new GenerateParameterDefault { MinLength = 32, Special = false }, secret: true, persist: true);
    var identity = builder.AddContainer("identity", "quay.io/keycloak/keycloak", "26.8.2")
        .WithArgs("start-dev", "--import-realm")
        .WithEnvironment("KC_BOOTSTRAP_ADMIN_USERNAME", "admin")
        .WithEnvironment("KC_BOOTSTRAP_ADMIN_PASSWORD", adminPassword)
        .WithEnvironment("TRACKNET_CLIENT_SECRET", clientSecret)
        .WithEnvironment("TRACKNET_MANAGEMENT_SECRET", managementSecret)
        .WithEnvironment("KC_HOSTNAME", "http://localhost:18080")
        .WithVolume(builder.Configuration["Identity:VolumeName"] ?? "tracknet-identity-data", "/opt/keycloak/data")
        .WithBindMount("../../identity/realm", "/opt/keycloak/data/import", isReadOnly: true)
        .WithBindMount("../../identity/themes/tracknet", "/opt/keycloak/themes/tracknet", isReadOnly: true)
        .WithHttpEndpoint(port: 18080, targetPort: 8080)
        .WithHttpHealthCheck("/realms/tracknet/.well-known/openid-configuration");
    api.WithEnvironment("Authentication__Authority", "http://localhost:18080/realms/tracknet")
        .WithEnvironment("Authentication__ClientId", "tracknet-web")
        .WithEnvironment("Authentication__ClientSecret", clientSecret)
        .WithEnvironment("Authentication__PublicOrigin", "http://localhost:4200")
        .WithEnvironment("IdentityManagement__ClientSecret", managementSecret)
        .WaitFor(identity);
}

var vitexEnabled = builder.Configuration.GetValue<bool>("Collectors:VitexProto2:Enabled");
var vitexPort = builder.Configuration.GetValue("Collectors:VitexProto2:Port", 5028);
var vitex = vitexEnabled ? builder.AddDotnetProject("vitex-proto2", "../TrackNet.Collectors.VitexProto2/TrackNet.Collectors.VitexProto2.csproj")
    .WithEnvironment("Gps__LegacyTimeZone", builder.Configuration["Collectors:LegacyTimeZone"] ?? throw new InvalidOperationException("Set Collectors:LegacyTimeZone before enabling GPS ingestion."))
    .WithEnvironment("Gps__CreatePartitions", builder.Configuration.GetValue<bool>("Collectors:CreatePartitions").ToString())
    .WithEnvironment("Receiver__Port", vitexPort.ToString())
    .WithEnvironment("Receiver__Address", "127.0.0.1")
    .WithEnvironment("ASPNETCORE_URLS", "http://localhost:5188")
    .WithHttpEndpoint(port: 5188, targetPort: 5188, isProxied: false)
    .WithEndpoint(port: vitexPort, targetPort: vitexPort, name: "tcp", scheme: "tcp", isProxied: false)
    .WithHttpHealthCheck("/health") : null;

var teltonikaEnabled = builder.Configuration.GetValue<bool>("Collectors:Teltonika:Enabled");
var teltonikaPort = builder.Configuration.GetValue("Collectors:Teltonika:Port", 5027);
var teltonika = teltonikaEnabled ? builder.AddDotnetProject("teltonika", "../TrackNet.Collectors.Teltonika/TrackNet.Collectors.Teltonika.csproj")
    .WithEnvironment("Gps__LegacyTimeZone", builder.Configuration["Collectors:LegacyTimeZone"] ?? throw new InvalidOperationException("Set Collectors:LegacyTimeZone before enabling GPS ingestion."))
    .WithEnvironment("Gps__CreatePartitions", builder.Configuration.GetValue<bool>("Collectors:CreatePartitions").ToString())
    .WithEnvironment("Receiver__Port", teltonikaPort.ToString())
    .WithEnvironment("Receiver__Address", "127.0.0.1")
    .WithEnvironment("ASPNETCORE_URLS", "http://localhost:5187")
    .WithHttpEndpoint(port: 5187, targetPort: 5187, isProxied: false)
    .WithEndpoint(port: teltonikaPort, targetPort: teltonikaPort, name: "tcp", scheme: "tcp", isProxied: false)
    .WithHttpHealthCheck("/health") : null;

var legacyEnabled = builder.Configuration.GetValue<bool>("Collectors:VitexLegacy:Enabled");
var legacyPort = builder.Configuration.GetValue("Collectors:VitexLegacy:Port", 5029);
var legacy = legacyEnabled ? builder.AddDotnetProject("vitex-legacy", "../TrackNet.Collectors.VitexLegacy/TrackNet.Collectors.VitexLegacy.csproj")
    .WithEnvironment("Gps__LegacyTimeZone", builder.Configuration["Collectors:LegacyTimeZone"] ?? throw new InvalidOperationException("Set Collectors:LegacyTimeZone before enabling GPS ingestion."))
    .WithEnvironment("Gps__CreatePartitions", builder.Configuration.GetValue<bool>("Collectors:CreatePartitions").ToString())
    .WithEnvironment("Receiver__Port", legacyPort.ToString())
    .WithEnvironment("Receiver__Address", "127.0.0.1")
    .WithEnvironment("ASPNETCORE_URLS", "http://localhost:5189")
    .WithHttpEndpoint(port: 5189, targetPort: 5189, isProxied: false)
    .WithEndpoint(port: legacyPort, targetPort: legacyPort, name: "tcp", scheme: "tcp", isProxied: false)
    .WithHttpHealthCheck("/health") : null;

var gl200Enabled = builder.Configuration.GetValue<bool>("Collectors:Gl200:Enabled");
var gl200Port = builder.Configuration.GetValue("Collectors:Gl200:Port", 5030);
var gl200 = gl200Enabled ? builder.AddDotnetProject("gl200", "../TrackNet.Collectors.Gl200/TrackNet.Collectors.Gl200.csproj")
    .WithEnvironment("Gps__LegacyTimeZone", builder.Configuration["Collectors:LegacyTimeZone"] ?? throw new InvalidOperationException("Set Collectors:LegacyTimeZone before enabling GPS ingestion."))
    .WithEnvironment("Gps__CreatePartitions", builder.Configuration.GetValue<bool>("Collectors:CreatePartitions").ToString())
    .WithEnvironment("Receiver__Port", gl200Port.ToString())
    .WithEnvironment("Receiver__Address", "127.0.0.1")
    .WithEnvironment("ASPNETCORE_URLS", "http://localhost:5190")
    .WithHttpEndpoint(port: 5190, targetPort: 5190, isProxied: false)
    .WithEndpoint(port: gl200Port, targetPort: gl200Port, name: "tcp", scheme: "tcp", isProxied: false)
    .WithHttpHealthCheck("/health") : null;

// Runtime status is private to collectors; the API only reads authenticated snapshots.
var connectionKey = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
api.WithEnvironment("Connections__Key", connectionKey);
var connectionIndex = 0;
if (vitex != null)
{
    vitex.WithEnvironment("Connections__Key", connectionKey);
    api.WithEnvironment($"Connections__Collectors__{connectionIndex++}", vitex.GetEndpoint("http"));
}
if (teltonika != null)
{
    teltonika.WithEnvironment("Connections__Key", connectionKey);
    api.WithEnvironment($"Connections__Collectors__{connectionIndex++}", teltonika.GetEndpoint("http"));
}

if (legacy != null)
{
    legacy.WithEnvironment("Connections__Key", connectionKey);
    api.WithEnvironment($"Connections__Collectors__{connectionIndex++}", legacy.GetEndpoint("http"));
}

if (gl200 != null)
{
    gl200.WithEnvironment("Connections__Key", connectionKey);
    api.WithEnvironment($"Connections__Collectors__{connectionIndex++}", gl200.GetEndpoint("http"));
}

// External is the default: never create, migrate or seed the legacy database.
if (builder.Configuration.GetValue<bool>("Database:UseContainer"))
{
    var database = builder.AddPostgres("postgres").WithImageTag("17")
        .WithDataVolume().AddDatabase("tracknet", builder.Configuration["Database:Name"] ?? "tracknet");
    api.WithReference(database).WaitFor(database);
    vitex?.WithReference(database).WaitFor(database);
    teltonika?.WithReference(database).WaitFor(database);
    legacy?.WithReference(database).WaitFor(database);
    gl200?.WithReference(database).WaitFor(database);
}
else if (!string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString("tracknet")))
{
    var database = builder.AddConnectionString("tracknet");
    api.WithReference(database);
    vitex?.WithReference(database);
    teltonika?.WithReference(database);
    legacy?.WithReference(database);
    gl200?.WithReference(database);
}
else if (vitexEnabled || teltonikaEnabled || legacyEnabled || gl200Enabled) throw new InvalidOperationException("GPS collectors require a configured database.");

builder.AddJavaScriptApp("frontend", "../../frontend", "start")
    .WithNpm()
    .WithReference(api)
    .WithEnvironment("API_URL", api.GetEndpoint("http"))
    .WithHttpEndpoint(port: 4200, targetPort: 4200, isProxied: false)
    .WithExternalHttpEndpoints()
    .WaitFor(api);

builder.Build().Run();
