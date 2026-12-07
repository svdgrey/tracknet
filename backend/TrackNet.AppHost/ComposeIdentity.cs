using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Dotnet;
using Microsoft.Extensions.Configuration;

internal static class ComposeIdentity
{
    public static IResourceBuilder<ContainerResource>? Configure(
        IDistributedApplicationBuilder builder, IResourceBuilder<DotnetProjectResource> api)
    {
        var origin = builder.AddParameter("public-origin");
        api.WithEnvironment("Authentication__PublicOrigin", origin)
            .WithEnvironment("Authentication__ClientId", "tracknet-web")
            .WithEnvironment("IdentityManagement__ClientId", "tracknet-management");

        if (!builder.Configuration.GetValue("Identity:UseContainer", true))
        {
            api.WithEnvironment("Authentication__Authority", builder.AddParameter("auth-authority"))
                .WithEnvironment("Authentication__ClientSecret", builder.AddParameter("identity-client-secret", secret: true))
                .WithEnvironment("IdentityManagement__ClientSecret", builder.AddParameter("identity-management-secret", secret: true));
            return null;
        }

        var adminPassword = Secret(builder, "identity-admin-password");
        var clientSecret = Secret(builder, "identity-client-secret");
        var managementSecret = Secret(builder, "identity-management-secret");
        var databasePassword = Secret(builder, "identity-db-password");
        var database = builder.AddPostgres("identity-db", password: databasePassword)
            .WithImageTag("17")
            .WithDataVolume(builder.Configuration["Identity:VolumeName"] ?? "identity-data")
            .WithEnvironment("POSTGRES_DB", "keycloak");

        // Image contains only realm/theme templates; runtime secrets stay in Compose parameters.
        var identity = builder.AddDockerfile("identity", "../../identity")
            .WithArgs("start", "--optimized", "--import-realm")
            .WithEnvironment("KC_DB_URL", "jdbc:postgresql://identity-db:5432/keycloak")
            .WithEnvironment("KC_DB_USERNAME", "postgres")
            .WithEnvironment("KC_DB_PASSWORD", databasePassword)
            .WithEnvironment("KC_BOOTSTRAP_ADMIN_USERNAME", "admin")
            .WithEnvironment("KC_BOOTSTRAP_ADMIN_PASSWORD", adminPassword)
            .WithEnvironment("KC_HTTP_ENABLED", "true")
            .WithEnvironment("KC_HTTP_RELATIVE_PATH", "/identity")
            .WithEnvironment("KC_PROXY_HEADERS", "xforwarded")
            .WithEnvironment("KC_HOSTNAME", ReferenceExpression.Create($"{origin}/identity"))
            .WithEnvironment("TRACKNET_PUBLIC_ORIGIN", origin)
            .WithEnvironment("TRACKNET_CLIENT_SECRET", clientSecret)
            .WithEnvironment("TRACKNET_MANAGEMENT_SECRET", managementSecret)
            .WithHttpEndpoint(targetPort: 8080)
            .WaitFor(database);

        api.WithEnvironment("Authentication__Authority", ReferenceExpression.Create($"{origin}/identity/realms/tracknet"))
            .WithEnvironment("Authentication__ClientSecret", clientSecret)
            .WithEnvironment("IdentityManagement__ClientSecret", managementSecret)
            .WaitFor(identity);
        return identity;
    }

    private static IResourceBuilder<ParameterResource> Secret(IDistributedApplicationBuilder builder, string name) =>
        builder.AddParameter(name, new GenerateParameterDefault { MinLength = 32, Special = false }, secret: true, persist: true);
}
