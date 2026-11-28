using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Aspire.Hosting.ApplicationModel;

var builder = DistributedApplication.CreateBuilder(args);
var api = builder.AddDotnetProject("api", "../TrackNet.Api/TrackNet.Api.csproj", options => options.LaunchProfileName = "http")
    .WithHttpHealthCheck("/alive");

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
        .WithVolume("tracknet-identity-data", "/opt/keycloak/data")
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

// External is the default: never create, migrate or seed the legacy database.
if (builder.Configuration.GetValue<bool>("Database:UseContainer"))
{
    var database = builder.AddPostgres("postgres").WithImageTag("17")
        .WithDataVolume().AddDatabase("tracknet");
    api.WithReference(database).WaitFor(database);
}
else if (!string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString("tracknet")))
{
    api.WithReference(builder.AddConnectionString("tracknet"));
}

builder.AddJavaScriptApp("frontend", "../../frontend", "start")
    .WithNpm()
    .WithReference(api)
    .WithEnvironment("API_URL", api.GetEndpoint("http"))
    .WithHttpEndpoint(port: 4200, targetPort: 4200, isProxied: false)
    .WithExternalHttpEndpoints()
    .WaitFor(api);

builder.Build().Run();
