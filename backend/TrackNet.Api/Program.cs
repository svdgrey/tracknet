using System.Runtime.InteropServices;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using TrackNet.Api;
using TrackNet.ServiceDefaults;
using Microsoft.EntityFrameworkCore;
using TrackNet.Data;
using TrackNet.Data.Migrations;
using TrackNet.Api.Authentication;
using TrackNet.Api.Users;
using TrackNet.Api.Vehicles;
using TrackNet.Api.Modules;
using TrackNet.Api.Monitoring;
using TrackNet.Api.Geozones;
using TrackNet.Api.SavedRoutes;
using TrackNet.Api.Catalogs;
using TrackNet.Api.Reports;

var importingUsers = args.Contains("--import-keycloak") || args.Contains("--import-legacy-users");
var builder = WebApplication.CreateBuilder(importingUsers ? [] : args);
builder.AddServiceDefaults();
builder.Services.AddTrackNetMigrations(services => services.GetRequiredService<LegacyDatabase>().Source);
builder.Services.AddProblemDetails();
builder.AddTrackNetAuthentication();
builder.Services.AddApiDocumentation();
builder.Services.AddVehicleReading();
builder.Services.AddHttpClient<ModuleConnections>();
builder.Services.AddScoped<ModuleManagement>();
builder.Services.AddScoped<IModuleTraceAccess, ModuleTraceAccess>();
builder.Services.AddHttpClient<ModuleTraceRelay>(client => client.Timeout = Timeout.InfiniteTimeSpan)
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddScoped<PositionDeletion>();
builder.Services.AddScoped<CatalogManagement>();
builder.Services.AddScoped<TagSearch>();
TrackNet.Api.Users.ModulePolicies.AddModulePolicies(builder.Services);
builder.Services.AddSingleton(GpsTrackGap.Read(builder.Configuration));
builder.Services.AddMonitoring();
builder.Services.AddReportJobs();
builder.Services.AddGeozones();
builder.Services.AddSavedRoutes();
builder.Services.AddRoadRouting();
builder.Services.AddAddressSearch();
builder.Services.AddScoped<UserManagement>();
builder.Services.AddScoped<IIdentityUsers, LocalIdentityUsers>();
builder.Services.AddDbContext<TrackNetDbContext>((services, options) =>
    options.UseNpgsql(services.GetRequiredService<LegacyDatabase>().Source
        ?? throw new InvalidOperationException("ConnectionStrings:tracknet is not configured.")));
builder.Services.AddScoped(services => new PositionReader(
    services.GetRequiredService<LegacyDatabase>().Source
        ?? throw new InvalidOperationException("ConnectionStrings:tracknet is not configured.")));
builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("postgresql");

var app = builder.Build();
if (importingUsers)
{
    Environment.ExitCode = await UserImportCommand.Run(app.Services, args);
    await app.DisposeAsync();
    return;
}
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api") && context.Request.Method is "POST" or "PUT" &&
        context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
        size.MaxRequestBodySize = 1_000_000;
    await next(context);
});
app.UseExceptionHandler();
app.UseAuthentication();
app.Use(ApiKeyAuthorization.EnforceApiKeyAccess);
app.UseAuthorization();
app.UseRateLimiter();
app.MapTrackNetAuthentication();
app.MapApiDocumentation();
app.MapUserManagement();
app.MapVehicleReading();
app.MapVehicleEditing();
app.MapModules();
app.MapModuleTrace();
app.MapCatalogs();
app.MapTagSearch();
app.MapMonitoring();
app.MapReportJobs();
app.MapGeozones();
app.MapSavedRoutes();
app.MapRoadRouting();
app.MapAddressSearch();
app.MapDefaultEndpoints();
app.MapGet("/api/system", async (HealthCheckService health, CancellationToken cancellationToken) =>
{
    var report = await health.CheckHealthAsync(check => check.Name == "postgresql", cancellationToken);
    return Results.Ok(new
    {
        name = "TrackNet", runtime = RuntimeInformation.FrameworkDescription,
        database = report.Entries["postgresql"].Description,
        stage = "foundation"
    });
})
    .AllowApiKeys().WithTags("System").Produces<SystemStatus>();
app.Run();

public partial class Program;
