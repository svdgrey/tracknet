using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Pipelines;

var builder = DistributedApplication.CreateBuilder(args);
// Deployment settings override development user-secrets without customer-specific code.
if (builder.ExecutionContext.IsPublishMode && Environment.GetEnvironmentVariable("TRACKNET_DEPLOYMENT_CONFIG") is string deploymentConfig)
    builder.Configuration.AddJsonFile(deploymentConfig, optional: false, reloadOnChange: false);
var compose = builder.AddDockerComposeEnvironment("compose")
    .WithDashboard(false)
    .WithPipelineConfiguration(context =>
    {
        // Aspire builds use temporary/local tags. With the default local Compose
        // registry, push only tags those images with the names written to .env.
        context.Steps.Single(step => step.Name == "prepare-compose").DependsOn("push");
    });
if (builder.Configuration["Deployment:Name"] is string deploymentName)
    compose.ConfigureComposeFile(file => file.Name = deploymentName);
var publishing = builder.ExecutionContext.IsPublishMode;
if (publishing && builder.Configuration.GetValue<bool>("Deployment:PullLatest"))
    compose.ConfigureComposeFile(file =>
    {
        foreach (var name in new[] { "api", "frontend", "identity", "vitex-proto2", "vitex-legacy", "teltonika", "gl200", "automate" })
            if (file.Services.TryGetValue(name, out var service)) service.PullPolicy = "always";
    });
if (publishing)
{
    // Fresh child build processes avoid reusing .NET 11 container tasks whose
    // temporary layer directory was removed after an earlier publish.
    Environment.SetEnvironmentVariable("MSBUILDDISABLENODEREUSE", "1");
    Environment.SetEnvironmentVariable("DOTNET_CLI_USE_MSBUILD_SERVER", "0");
}
var api = builder.AddDotnetProject("api", "../TrackNet.Api/TrackNet.Api.csproj", options => options.LaunchProfileName = "http")
    .WithHttpHealthCheck("/alive")
    .WithEnvironment("Authentication__CookieName", builder.Configuration["Database:Name"] is string databaseName ? "tracknet-session-" + databaseName : "tracknet-session");

var composeIdentity = publishing ? ComposeIdentity.Configure(builder, api) : null;

if (builder.Configuration.GetValue("Routing:UseContainer", publishing))
{
    var dataset = builder.Configuration["Routing:DatasetName"] ?? (publishing ? "region" : "kyiv");
    if (string.IsNullOrWhiteSpace(dataset) || dataset.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_'))
        throw new InvalidOperationException("Routing:DatasetName must contain only ASCII letters, digits, '-' or '_'.");
    var osrm = builder.AddContainer("osrm", "ghcr.io/project-osrm/osrm-backend", builder.Configuration["Routing:ImageTag"] ?? "v6.0.0")
        .WithArgs("osrm-routed", "--algorithm", "mld", "--max-viaroute-size", "100", $"/data/{dataset}.osrm")
        .WithHttpEndpoint(targetPort: 5000);
    if (builder.Configuration["Routing:ImageSha256"] is string imageSha256)
        osrm.WithImageSHA256(imageSha256);
    if (publishing)
        osrm.PublishAsDockerComposeService((resource, service) =>
            service.AddVolume(new Aspire.Hosting.Docker.Resources.ServiceNodes.Volume
            {
                Name = "osrm-data", Type = "bind", ReadOnly = true,
                Source = builder.Configuration["Routing:DataDirectory"] ?? "./maps/osrm", Target = "/data"
            }));
    else
    {
        var data = Path.GetFullPath(builder.Configuration["Routing:DataDirectory"] ?? Path.Combine(builder.AppHostDirectory, "../../.local/osrm"));
        if (!File.Exists(Path.Combine(data, $"{dataset}.osrm.partition")) || !File.Exists(Path.Combine(data, $"{dataset}.osrm.cells")) || !File.Exists(Path.Combine(data, $"{dataset}.osrm.mldgr")))
            throw new InvalidOperationException("Prepare OSRM data first: scripts/Prepare-Osrm.ps1.");
        osrm.WithBindMount(data, "/data", isReadOnly: true);
    }
    api.WithEnvironment("Routing__BaseUrl", osrm.GetEndpoint("http")).WaitFor(osrm);
}
else if (!string.IsNullOrWhiteSpace(builder.Configuration["Routing:BaseUrl"]))
    api.WithEnvironment("Routing__BaseUrl", builder.Configuration["Routing:BaseUrl"]!);

if (builder.Configuration.GetValue("Geocoding:UseContainer", publishing))
{
    var imageTag = builder.Configuration["Geocoding:ImageTag"] ?? "5.3";
    var databasePath = imageTag switch
    {
        "4.4" => "/var/lib/postgresql/14/main",
        "5.3" => "/var/lib/postgresql/16/main",
        _ => throw new InvalidOperationException("Supported Nominatim image tags: 4.4 (PostgreSQL 14), 5.3 (PostgreSQL 16).")
    };
    var externalVolume = publishing ? builder.Configuration["Geocoding:ExternalVolumeName"] : null;
    var pbfFileName = publishing ? builder.Configuration["Geocoding:PbfFileName"] ?? "region.osm.pbf" : "region.osm.pbf";
    if (pbfFileName.Contains('/') || pbfFileName.Contains('\\') || !pbfFileName.EndsWith(".osm.pbf", StringComparison.Ordinal))
        throw new InvalidOperationException("Geocoding:PbfFileName must be an .osm.pbf file name without directory components.");
    var volumeName = externalVolume ?? builder.Configuration["Geocoding:VolumeName"] ?? (publishing ? "nominatim-data" : $"tracknet-nominatim-{imageTag.Replace('.', '-')}-data");
    var geocoder = builder.AddContainer("nominatim", "mediagis/nominatim", imageTag)
        .WithVolume(volumeName, databasePath)
        .WithEnvironment("PBF_PATH", "/data/" + pbfFileName)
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
    if (externalVolume is null)
    {
        var password = builder.AddParameter("geocoding-db-password", new GenerateParameterDefault { MinLength = 32, Special = false }, secret: true, persist: true);
        geocoder.WithEnvironment("NOMINATIM_PASSWORD", password);
    }
    else
        compose.ConfigureComposeFile(file =>
        {
            // Exact Docker volume name: no Compose project prefix, no new empty DB.
            file.Volumes[volumeName].External = true;
            file.Volumes[volumeName].Driver = null;
        });
    if (publishing)
        geocoder.PublishAsDockerComposeService((resource, service) =>
            service.AddVolume(new Aspire.Hosting.Docker.Resources.ServiceNodes.Volume
            {
                Name = "nominatim-import", Type = "bind", ReadOnly = true,
                Source = builder.Configuration["Geocoding:ImportDirectory"] ?? "./maps/import", Target = "/data"
            }));
    else
    {
        var pbf = Path.GetFullPath(builder.Configuration["Geocoding:PbfPath"] ?? Path.Combine(builder.AppHostDirectory, "../../.local/osrm/kyiv.osm.pbf"));
        if (!File.Exists(pbf)) throw new InvalidOperationException("Set Geocoding:PbfPath to a local OSM PBF file (the OSRM Kyiv extract can be reused).");
        geocoder.WithBindMount(pbf, "/data/region.osm.pbf", isReadOnly: true);
    }
    // Imports can take minutes. The rest of TrackNet remains available while the service starts.
    api.WithEnvironment("Geocoding__BaseUrl", geocoder.GetEndpoint("http"));
}
else if (!string.IsNullOrWhiteSpace(builder.Configuration["Geocoding:BaseUrl"]))
    api.WithEnvironment("Geocoding__BaseUrl", builder.Configuration["Geocoding:BaseUrl"]!);

// Local development keeps its existing identity volume and localhost URLs.
if (!publishing && builder.Environment.IsDevelopment() && builder.Configuration.GetValue("Identity:UseContainer", true))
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
        .WithEnvironment("TRACKNET_PUBLIC_ORIGIN", "http://localhost:4200")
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
    .WithEnvironment("Gps__CreatePartitions", builder.Configuration.GetValue("Collectors:CreatePartitions", true).ToString())
    .WithEnvironment("Receiver__Port", vitexPort.ToString())
    .WithEnvironment("Receiver__Address", publishing ? "0.0.0.0" : "127.0.0.1")
    .WithEnvironment("ASPNETCORE_URLS", publishing ? "http://0.0.0.0:5188" : "http://localhost:5188")
    .WithHttpEndpoint(port: 5188, targetPort: 5188, isProxied: false)
    .WithEndpoint(port: vitexPort, targetPort: vitexPort, name: "tcp", scheme: "tcp", isProxied: false)
    .WithHttpHealthCheck("/health") : null;

var teltonikaEnabled = builder.Configuration.GetValue<bool>("Collectors:Teltonika:Enabled");
var teltonikaPort = builder.Configuration.GetValue("Collectors:Teltonika:Port", 5027);
var teltonika = teltonikaEnabled ? builder.AddDotnetProject("teltonika", "../TrackNet.Collectors.Teltonika/TrackNet.Collectors.Teltonika.csproj")
    .WithEnvironment("Gps__LegacyTimeZone", builder.Configuration["Collectors:LegacyTimeZone"] ?? throw new InvalidOperationException("Set Collectors:LegacyTimeZone before enabling GPS ingestion."))
    .WithEnvironment("Gps__CreatePartitions", builder.Configuration.GetValue("Collectors:CreatePartitions", true).ToString())
    .WithEnvironment("Receiver__Port", teltonikaPort.ToString())
    .WithEnvironment("Receiver__Address", publishing ? "0.0.0.0" : "127.0.0.1")
    .WithEnvironment("ASPNETCORE_URLS", publishing ? "http://0.0.0.0:5187" : "http://localhost:5187")
    .WithHttpEndpoint(port: 5187, targetPort: 5187, isProxied: false)
    .WithEndpoint(port: teltonikaPort, targetPort: teltonikaPort, name: "tcp", scheme: "tcp", isProxied: false)
    .WithHttpHealthCheck("/health") : null;

var legacyEnabled = builder.Configuration.GetValue<bool>("Collectors:VitexLegacy:Enabled");
var legacyPort = builder.Configuration.GetValue("Collectors:VitexLegacy:Port", 5029);
var legacy = legacyEnabled ? builder.AddDotnetProject("vitex-legacy", "../TrackNet.Collectors.VitexLegacy/TrackNet.Collectors.VitexLegacy.csproj")
    .WithEnvironment("Gps__LegacyTimeZone", builder.Configuration["Collectors:LegacyTimeZone"] ?? throw new InvalidOperationException("Set Collectors:LegacyTimeZone before enabling GPS ingestion."))
    .WithEnvironment("Gps__CreatePartitions", builder.Configuration.GetValue("Collectors:CreatePartitions", true).ToString())
    .WithEnvironment("Receiver__Port", legacyPort.ToString())
    .WithEnvironment("Receiver__Address", publishing ? "0.0.0.0" : "127.0.0.1")
    .WithEnvironment("ASPNETCORE_URLS", publishing ? "http://0.0.0.0:5189" : "http://localhost:5189")
    .WithHttpEndpoint(port: 5189, targetPort: 5189, isProxied: false)
    .WithEndpoint(port: legacyPort, targetPort: legacyPort, name: "tcp", scheme: "tcp", isProxied: false)
    .WithHttpHealthCheck("/health") : null;

var gl200Enabled = builder.Configuration.GetValue<bool>("Collectors:Gl200:Enabled");
var gl200Port = builder.Configuration.GetValue("Collectors:Gl200:Port", 5030);
var gl200 = gl200Enabled ? builder.AddDotnetProject("gl200", "../TrackNet.Collectors.Gl200/TrackNet.Collectors.Gl200.csproj")
    .WithEnvironment("Gps__LegacyTimeZone", builder.Configuration["Collectors:LegacyTimeZone"] ?? throw new InvalidOperationException("Set Collectors:LegacyTimeZone before enabling GPS ingestion."))
    .WithEnvironment("Gps__CreatePartitions", builder.Configuration.GetValue("Collectors:CreatePartitions", true).ToString())
    .WithEnvironment("Receiver__Port", gl200Port.ToString())
    .WithEnvironment("Receiver__Address", publishing ? "0.0.0.0" : "127.0.0.1")
    .WithEnvironment("ASPNETCORE_URLS", publishing ? "http://0.0.0.0:5190" : "http://localhost:5190")
    .WithHttpEndpoint(port: 5190, targetPort: 5190, isProxied: false)
    .WithEndpoint(port: gl200Port, targetPort: gl200Port, name: "tcp", scheme: "tcp", isProxied: false)
    .WithHttpHealthCheck("/health") : null;

GpsQualityConfiguration.Apply(builder, vitex, teltonika, legacy, gl200);
var automate = AutomateCollector.Add(builder, publishing);

// Runtime status is private to collectors; the API only reads authenticated snapshots.
var connectionKey = builder.AddParameter("collector-connection-key",
    new GenerateParameterDefault { MinLength = 64, Special = false }, secret: true, persist: true);
api.WithEnvironment("Connections__Key", connectionKey);
var connectionIndex = 0;
if (vitex != null)
{
    vitex.WithEndpoint("tcp", endpoint => endpoint.IsExternal = publishing);
    vitex.WithEnvironment("Connections__Key", connectionKey);
    api.WithEnvironment($"Connections__Collectors__{connectionIndex++}", vitex.GetEndpoint("http"));
}
if (teltonika != null)
{
    teltonika.WithEndpoint("tcp", endpoint => endpoint.IsExternal = publishing);
    teltonika.WithEnvironment("Connections__Key", connectionKey);
    api.WithEnvironment($"Connections__Collectors__{connectionIndex++}", teltonika.GetEndpoint("http"));
}

if (legacy != null)
{
    legacy.WithEndpoint("tcp", endpoint => endpoint.IsExternal = publishing);
    legacy.WithEnvironment("Connections__Key", connectionKey);
    api.WithEnvironment($"Connections__Collectors__{connectionIndex++}", legacy.GetEndpoint("http"));
}

if (gl200 != null)
{
    gl200.WithEndpoint("tcp", endpoint => endpoint.IsExternal = publishing);
    gl200.WithEnvironment("Connections__Key", connectionKey);
    api.WithEnvironment($"Connections__Collectors__{connectionIndex++}", gl200.GetEndpoint("http"));
}

if (automate != null)
{
    automate.WithEnvironment("Connections__Key", connectionKey);
    api.WithEnvironment($"Connections__Collectors__{connectionIndex++}", automate.GetEndpoint("http"));
}

// Compose owns PostgreSQL by default; local development keeps its existing opt-in.
// This initializes an empty database only, never restores or migrates the legacy schema.
if (builder.Configuration.GetValue("Database:UseContainer", publishing))
{
    var postgres = builder.AddPostgres("postgres").WithImageTag("17");
    var name = builder.Configuration["Database:Name"] ?? "tracknet";
    if (publishing)
    {
        // Keep the path relative to the generated Compose file, not the build machine.
        postgres.WithEnvironment("POSTGRES_DB", name)
            .PublishAsDockerComposeService((resource, service) =>
                service.AddVolume(new Aspire.Hosting.Docker.Resources.ServiceNodes.Volume
                {
                    Name = "postgres-data",
                    Type = "bind",
                    Source = builder.Configuration["Database:DataDirectory"] ?? "./data",
                    Target = "/var/lib/postgresql/data"
                }));
    }
    else
        postgres.WithDataVolume();
    var database = postgres.AddDatabase("tracknet", name);
    api.WithReference(database).WaitFor(database);
    vitex?.WithReference(database).WaitFor(database);
    teltonika?.WithReference(database).WaitFor(database);
    legacy?.WithReference(database).WaitFor(database);
    gl200?.WithReference(database).WaitFor(database);
    automate?.WithReference(database).WaitFor(database);
}
else if (publishing || !string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString("tracknet")))
{
    var database = builder.AddConnectionString("tracknet");
    api.WithReference(database);
    vitex?.WithReference(database);
    teltonika?.WithReference(database);
    legacy?.WithReference(database);
    gl200?.WithReference(database);
    automate?.WithReference(database);
}
else if (vitexEnabled || teltonikaEnabled || legacyEnabled || gl200Enabled || automate != null) throw new InvalidOperationException("Collectors require a configured database.");

if (publishing)
{
    var frontend = builder.AddDockerfile("frontend", "../../frontend")
        .WithEnvironment("API_URL", api.GetEndpoint("http"))
        .WithHttpEndpoint(port: builder.Configuration.GetValue("Frontend:Port", 4200), targetPort: 8080)
        .WithExternalHttpEndpoints()
        .WaitFor(api);
    if (composeIdentity is not null)
        frontend.WithEnvironment("IDENTITY_URL", composeIdentity.GetEndpoint("http")).WaitFor(composeIdentity);
}
else
{
    builder.AddJavaScriptApp("frontend", "../../frontend", "start")
        .WithNpm()
        .WithReference(api)
        .WithEnvironment("API_URL", api.GetEndpoint("http"))
        .WithHttpEndpoint(port: 4200, targetPort: 4200, isProxied: false)
        .WithExternalHttpEndpoints()
        .WaitFor(api);
}

builder.Build().Run();
