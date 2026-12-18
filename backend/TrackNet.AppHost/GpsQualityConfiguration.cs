using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Dotnet;
using Microsoft.Extensions.Configuration;

internal static class GpsQualityConfiguration
{
    public static void Apply(IDistributedApplicationBuilder builder,
        IResourceBuilder<DotnetProjectResource> api,
        params IResourceBuilder<DotnetProjectResource>?[] collectors)
    {
        var gap = builder.AddParameter("gps-track-gap-minutes", builder.Configuration["Parameters:gps-track-gap-minutes"] ?? "60");
        api.WithEnvironment("Gps__TrackGapMinutes", gap);
        if (collectors.All(c => c == null)) return;
        // Published parameters become editable entries in .env. Development can
        // override the same Parameters:* keys through user-secrets or environment.
        var future = builder.AddParameter("gps-future-policy", builder.Configuration["Parameters:gps-future-policy"] ?? "Discard");
        var tolerance = builder.AddParameter("gps-max-future-seconds", builder.Configuration["Parameters:gps-max-future-seconds"] ?? "60");
        var enabled = builder.AddParameter("gps-habitat-enabled", builder.Configuration["Parameters:gps-habitat-enabled"] ?? "false");
        var topLeft = builder.AddParameter("gps-habitat-top-left", builder.Configuration["Parameters:gps-habitat-top-left"] ?? "90,-180");
        var bottomRight = builder.AddParameter("gps-habitat-bottom-right", builder.Configuration["Parameters:gps-habitat-bottom-right"] ?? "-90,180");
        foreach (var collector in collectors)
        {
            collector?.WithEnvironment("Gps__TrackGapMinutes", gap)
                .WithEnvironment("Gps__Quality__FuturePolicy", future)
                .WithEnvironment("Gps__Quality__MaxFutureSeconds", tolerance)
                .WithEnvironment("Gps__Quality__HabitatArea__Enabled", enabled)
                .WithEnvironment("Gps__Quality__HabitatArea__TopLeft", topLeft)
                .WithEnvironment("Gps__Quality__HabitatArea__BottomRight", bottomRight);
        }
    }
}
