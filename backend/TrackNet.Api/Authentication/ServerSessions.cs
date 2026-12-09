using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace TrackNet.Api.Authentication;

public static class ServerSessions
{
    public static void AddServerSessions(this WebApplicationBuilder builder)
    {
        builder.Services.TryAddSingleton<LegacyDatabase>();
        builder.Services.AddSingleton<SessionDatabase>();
        builder.Services.AddSingleton<PostgresTicketStore>();
        builder.Services.AddSingleton<ITicketStore>(services => services.GetRequiredService<PostgresTicketStore>());
        builder.Services.AddOptions<CookieAuthenticationOptions>(AuthenticationExtensions.CookieScheme)
            .Configure<ITicketStore>((options, store) => options.SessionStore = store);

        // The DB is optional only for the unauthenticated scaffold/health endpoints.
        // There is never a fallback to client-side tickets or an in-memory session store.
        if (!string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString("tracknet")))
        {
            builder.Services.AddDataProtection().SetApplicationName("TrackNet");
            builder.Services.AddSingleton<PostgresDataProtectionKeys>();
            builder.Services.AddOptions<KeyManagementOptions>().Configure<PostgresDataProtectionKeys>(
                (options, repository) => options.XmlRepository = repository);
        }
        builder.Services.AddHostedService<SessionCleanup>();
    }
}

public sealed class SessionCleanup(SessionDatabase database, PostgresTicketStore store, ILogger<SessionCleanup> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!database.IsConfigured) return;
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        try
        {
            do
            {
                try
                {
                    while (await store.DeleteExpired(stoppingToken) == 1000)
                        stoppingToken.ThrowIfCancellationRequested();
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                catch (Exception error)
                {
                    // Never log SQL parameters, cookie values, tickets or key XML.
                    logger.LogWarning("Expired session cleanup failed ({ErrorType}); will retry next hour.", error.GetType().Name);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
