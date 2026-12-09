using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Vitex.Messages;

namespace TrackNet.Gps.Messaging;

public static class CollectorMessaging
{
    public static string DeviceKey(string protocol, int moduleId) => $"{protocol}/module/{moduleId.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

    public static IServiceCollection AddCollectorMessaging(this IServiceCollection services, MessageDeliveryOptions? options = null)
    {
        services.AddSingleton<PostgresDeviceMessageStore>();
        services.AddSingleton<IDeviceMessageStore>(sp => sp.GetRequiredService<PostgresDeviceMessageStore>());
        services.AddSingleton(sp => new DeviceMessageManager(sp.GetRequiredService<IDeviceMessageStore>(), options));
        // Finish additive migrations before the TCP listener accepts devices.
        services.AddHostedService<InitializeQueue>();
        return services;
    }

    private sealed class InitializeQueue(PostgresDeviceMessageStore store) : IHostedService
    {
        public Task StartAsync(CancellationToken ct) => store.Initialize(ct);
        public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
    }

    public static DeviceCapabilities ReadCapabilities(string code) => new(
        new Dictionary<string, DriverProperty>(), new Dictionary<string, DriverCommand> { [code] = new(new Dictionary<string, MessageValueType>()) });

    public static DevicePacket Result(DevicePacket request, bool success, string? error = null, params DeviceMessage[] data) => new(
        Guid.NewGuid(), request.DeviceId, null, null, DateTimeOffset.UtcNow,
        [new ResultMessage(Guid.NewGuid(), request.Messages[0].Id, success ? DeviceResultStatus.Completed : DeviceResultStatus.Failed,
            AcknowledgementLevel.Device, error), .. data]);
}
