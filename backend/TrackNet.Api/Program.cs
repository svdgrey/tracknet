using System.Runtime.InteropServices;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using TrackNet.Api;
using TrackNet.ServiceDefaults;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.Services.AddProblemDetails();
builder.Services.AddSingleton<LegacyDatabase>();
builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("postgresql");

var app = builder.Build();
app.UseExceptionHandler();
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
});
app.Run();

public partial class Program;
