using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Dotnet;
using Microsoft.Extensions.Configuration;

internal static class AutomateCollector
{
    public static IResourceBuilder<DotnetProjectResource>? Add(IDistributedApplicationBuilder builder, bool publishing)
    {
        var config = builder.Configuration.GetSection("Collectors:Automate");
        if (!config.GetValue<bool>("Enabled")) return null;
        var zone = config["DeviceTimeZone"];
        if (string.IsNullOrWhiteSpace(zone)) throw new InvalidOperationException("Set Collectors:Automate:DeviceTimeZone explicitly.");
        _ = TimeZoneInfo.FindSystemTimeZoneById(zone);
        var port = config.GetValue("Port", 5031);
        var collector = builder.AddDotnetProject("automate", "../TrackNet.Collectors.Automate/TrackNet.Collectors.Automate.csproj")
            .WithEnvironment("Automate__DeviceTimeZone", zone)
            .WithEnvironment("Automate__WireProfile", config["WireProfile"] ?? "V2p")
            .WithEnvironment("Receiver__Port", port.ToString())
            .WithEnvironment("Receiver__Address", publishing ? "0.0.0.0" : "127.0.0.1")
            .WithEnvironment("ASPNETCORE_URLS", publishing ? "http://0.0.0.0:5191" : "http://localhost:5191")
            .WithHttpEndpoint(port: 5191, targetPort: 5191, isProxied: false)
            .WithEndpoint(port: port, targetPort: port, name: "tcp", scheme: "tcp", isProxied: false)
            .WithHttpHealthCheck("/health");
        collector.WithEndpoint("tcp", endpoint => endpoint.IsExternal = publishing);
        foreach (var name in new[] { "RegistrationTimeoutSeconds", "FrameTimeoutSeconds", "SyncAdvanceSeconds", "CloseAfterDisconnectStatus" })
            if (config[name] is string value) collector.WithEnvironment($"Automate__{name}", value);
        foreach (var model in config.GetSection("OutputControlModels").GetChildren())
            collector.WithEnvironment($"Automate__OutputControlModels__{model.Key}", model.Value!);
        return collector;
    }
}
