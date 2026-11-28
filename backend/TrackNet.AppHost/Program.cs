using Microsoft.Extensions.Configuration;

var builder = DistributedApplication.CreateBuilder(args);
var api = builder.AddDotnetProject("api", "../TrackNet.Api/TrackNet.Api.csproj", options => options.LaunchProfileName = "http")
    .WithHttpHealthCheck("/alive");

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
