using TrackNet.Api.Authentication;
using TrackNet.Api.Users;

namespace TrackNet.Api.Monitoring;

public static class MonitoringEndpoints
{
    public static void AddMonitoring(this IServiceCollection services)
    {
        services.AddSingleton<MapTiles>();
        services.AddHttpClient(nameof(MapTiles), client =>
        {
            client.Timeout = TimeSpan.FromSeconds(25);
            client.MaxResponseContentBufferSize = 2_000_000;
            client.DefaultRequestHeaders.UserAgent.ParseAdd("TrackNet/1.0");
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        services.AddScoped<MonitoringReader>();
        services.AddScoped<SensorReader>();
        services.AddScoped<FuelCalibration>();
        services.AddScoped<FuelHistory>();
        services.AddScoped<HistoryReader>();
        services.AddScoped<GeozoneHistoryReader>();
        services.AddScoped<GeozoneReport>();
        services.AddScoped<TripReport>();
        services.AddScoped<ModuleStateReport>();
        services.AddScoped<GeozoneStopReport>();
        services.AddAuthorization(options => options.AddPolicy("map.read", policy => policy.RequireAuthenticatedUser()
            .RequireAssertion(context => context.Resource is HttpContext http && http.Items[typeof(CurrentUser)] is CurrentUser user &&
                UserRights.Parse(user.Rights.GetRawText()).Map.View)));
    }
    public static void MapMonitoring(this WebApplication app)
    {
        app.MapVehicleWindows();
        var tiles = app.Services.GetRequiredService<MapTiles>();
        app.MapGet(MapTiles.Path, tiles.Get).RequireAuthorization("map.read")
            .AllowApiKeys().WithTags("Monitoring").Produces(200, contentType: "image/png")
            .Produces(404).Produces(502).Produces(504);
        app.MapGet("/api/monitoring/vehicles/{id:int}/fuel-history", async (int id, int? sensor, string from, string to, decimal? minimumChangeLitres, FuelHistory history, IUserDirectory directory, HttpContext http, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            try
            {
                var actor = (CurrentUser)http.Items[typeof(CurrentUser)]!;
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(30));
                var result = await history.Read(actor.Id,id,sensor,from,to,deadline.Token,minimumChangeLitres ?? 20);
                var current = await directory.FindEnabledAsync(actor.Id, ct);
                if (current == null || current.SessionVersion != actor.SessionVersion) return Results.Unauthorized();
                if (!UserRights.Parse(current.Rights.GetRawText()).Map.View) return Results.Forbid();
                return Results.Ok(result);
            }
            catch (ManagementException ex) { return Results.Json(new { message = ex.Message }, statusCode: ex.Status); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Results.Json(new { message = "Скоротіть період і повторіть запит." }, statusCode: 422); }
        }).RequireAuthorization("map.read")
            .AllowApiKeys().WithTags("Monitoring").Produces<FuelHistoryResult>();
        app.MapGet("/api/monitoring/vehicles/{id:int}/sensors", async (int id, SensorReader reader, IUserDirectory directory, HttpContext http, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            try
            {
                var actor = (CurrentUser)http.Items[typeof(CurrentUser)]!;
                var result = await reader.Read(actor.Id, id, ct);
                var current = await directory.FindEnabledAsync(actor.Id, ct);
                if (current == null || current.SessionVersion != actor.SessionVersion) return Results.Unauthorized();
                if (!UserRights.Parse(current.Rights.GetRawText()).Map.View) return Results.Forbid();
                return Results.Ok(result);
            }
            catch (ManagementException ex) { return Results.Json(new { message = ex.Message }, statusCode: ex.Status); }
        }).RequireAuthorization("map.read")
            .AllowApiKeys().WithTags("Monitoring").Produces<SensorSnapshot>();
        app.MapGet("/api/reports/geozones", async (string from, string to, string vehicles, string zones, string? format, GeozoneReport reports, IUserDirectory directory, HttpContext http, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            try
            {
                if (format is not (null or "json" or "xlsx")) throw new ManagementException(400, "Невідомий формат звіту.");
                var vehicleIds = GeozoneReport.ParseIds(vehicles, 50); var zoneIds = GeozoneReport.ParseIds(zones, 100);
                var actor = (CurrentUser)http.Items[typeof(CurrentUser)]!;
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(120));
                var report = await reports.Read(actor.Id, from, to, vehicleIds, zoneIds, deadline.Token);
                var file = format == "xlsx" ? GeozoneReport.Excel(report, deadline.Token) : null;
                await reports.VerifyVehicles(actor.Id, report.Totals.Select(t => t.Vehicle).ToArray(), ct);
                var current = await directory.FindEnabledAsync(actor.Id, ct);
                if (current == null || current.SessionVersion != actor.SessionVersion) return Results.Unauthorized();
                if (!UserRights.Parse(current.Rights.GetRawText()).Geozones.View || !UserRights.Parse(current.Rights.GetRawText()).Reports.Edit) return Results.Forbid();
                return file == null ? Results.Ok(report) : Results.File(file, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"geozones-{from}-{to}.xlsx");
            }
            catch (ManagementException ex) { return Results.Json(new { message = ex.Message }, statusCode: ex.Status); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Results.Json(new { message = "Формування триває надто довго. Скоротіть період або вибір транспорту." }, statusCode: 422); }
        }).RequireAuthorization("reports.edit", "geozones.read")
            .AllowApiKeys().WithTags("Reports").Produces<GeozoneReportData>();
        app.MapGet("/api/reports/geozone-stops", async (string from, string to, string vehicles, string zones, string? format, GeozoneStopReport reports, GeozoneReport access, IUserDirectory directory, HttpContext http, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            try
            {
                if (format is not (null or "json" or "xlsx")) throw new ManagementException(400, "Невідомий формат звіту.");
                var vehicleIds = GeozoneReport.ParseIds(vehicles, 50); var zoneIds = GeozoneReport.ParseIds(zones, 100);
                var actor = (CurrentUser)http.Items[typeof(CurrentUser)]!;
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(120));
                var report = await reports.Read(actor.Id, from, to, vehicleIds, zoneIds, deadline.Token);
                var file = format == "xlsx" ? GeozoneStopReport.Excel(report, deadline.Token) : null;
                await access.VerifyVehicles(actor.Id, report.Quality.Select(t => t.Vehicle).ToArray(), ct);
                var current = await directory.FindEnabledAsync(actor.Id, ct);
                if (current == null || current.SessionVersion != actor.SessionVersion) return Results.Unauthorized();
                if (!UserRights.Parse(current.Rights.GetRawText()).Geozones.View || !UserRights.Parse(current.Rights.GetRawText()).Reports.Edit) return Results.Forbid();
                return file == null ? Results.Ok(report) : Results.File(file, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"geozone-stops-{from}-{to}.xlsx");
            }
            catch (ManagementException ex) { return Results.Json(new { message = ex.Message }, statusCode: ex.Status); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Results.Json(new { message = "Формування триває надто довго. Скоротіть період або вибір транспорту." }, statusCode: 422); }
        }).RequireAuthorization("reports.edit", "geozones.read")
            .AllowApiKeys().WithTags("Reports").Produces<ZoneStopReportData>();
        app.MapGet("/api/reports/trips", async (string from, string to, string vehicles, string? format, string? view, TripReport reports, GeozoneReport access, IUserDirectory directory, HttpContext http, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            try
            {
                if (format is not (null or "json" or "xlsx")) throw new ManagementException(400, "Невідомий формат звіту.");
                var vehicleIds = GeozoneReport.ParseIds(vehicles, 50);
                var actor = (CurrentUser)http.Items[typeof(CurrentUser)]!;
                if (view == "summary" && !UserRights.Parse(actor.Rights.GetRawText()).Geozones.View) return Results.Forbid();
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(120));
                var report = await reports.Read(actor.Id, from, to, vehicleIds, deadline.Token, view ?? "combined");
                var file = format == "xlsx" ? TripReport.Excel(report, deadline.Token) : null;
                await access.VerifyVehicles(actor.Id, report.Totals.Select(t => t.Vehicle).ToArray(), ct);
                var current = await directory.FindEnabledAsync(actor.Id, ct);
                if (current == null || current.SessionVersion != actor.SessionVersion) return Results.Unauthorized();
                if (!UserRights.Parse(current.Rights.GetRawText()).Reports.Edit) return Results.Forbid();
                return file == null ? Results.Ok(report) : Results.File(file, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"trips-{from}-{to}.xlsx");
            }
            catch (ManagementException ex) { return Results.Json(new { message = ex.Message }, statusCode: ex.Status); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Results.Json(new { message = "Формування триває надто довго. Скоротіть період або вибір транспорту." }, statusCode: 422); }
        }).RequireAuthorization("reports.edit")
            .AllowApiKeys().WithTags("Reports").Produces<TripReportData>();
        app.MapGet("/api/reports/module-state", async (string at, string vehicles, string? format, ModuleStateReport reports, IUserDirectory directory, HttpContext http, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            try
            {
                if (format is not (null or "json" or "xlsx")) throw new ManagementException(400, "Невідомий формат звіту.");
                var vehicleIds = GeozoneReport.ParseIds(vehicles, 50);
                var actor = (CurrentUser)http.Items[typeof(CurrentUser)]!;
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(120));
                var report = await reports.Read(actor.Id, at, vehicleIds, deadline.Token);
                var file = format == "xlsx" ? ModuleStateReport.Excel(report, deadline.Token) : null;
                await reports.Verify(actor.Id, report, ct);
                var current = await directory.FindEnabledAsync(actor.Id, ct);
                if (current == null || current.SessionVersion != actor.SessionVersion) return Results.Unauthorized();
                if (!UserRights.Parse(current.Rights.GetRawText()).Geozones.View || !UserRights.Parse(current.Rights.GetRawText()).Modules.View || !UserRights.Parse(current.Rights.GetRawText()).Reports.Edit) return Results.Forbid();
                return file == null ? Results.Ok(report) : Results.File(file, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"module-state-{report.At:yyyy-MM-dd-HHmmss}.xlsx");
            }
            catch (ManagementException ex) { return Results.Json(new { message = ex.Message }, statusCode: ex.Status); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Results.Json(new { message = "Формування триває надто довго. Скоротіть період або вибір транспорту." }, statusCode: 422); }
        }).RequireAuthorization("reports.edit", "modules.read", "geozones.read")
            .AllowApiKeys().WithTags("Reports").Produces<ModuleStateData>();
        var api = app.MapGroup("/api/monitoring").RequireAuthorization("map.read");
        api.AddEndpointFilter(async (context, next) => { context.HttpContext.Response.Headers.CacheControl = "no-store"; return await next(context); });
        api.MapGet("", async (MonitoringReader reader, IUserDirectory directory, HttpContext http, CancellationToken ct) =>
        {
            var actor = (CurrentUser)http.Items[typeof(CurrentUser)]!;
            var result = await reader.Read(actor.Id, ct, UserRights.Parse(actor.Rights.GetRawText()));
            var current = await directory.FindEnabledAsync(actor.Id, ct);
            if (current == null || current.SessionVersion != actor.SessionVersion) return Results.Unauthorized();
            if (!UserRights.Parse(current.Rights.GetRawText()).Map.View) return Results.Forbid();
            return Results.Ok(result);
        })
            .AllowApiKeys().WithTags("Monitoring").Produces<MonitoringSnapshot>();
        api.MapGet("/vehicles/{id:int}/history", async (int id, string from, string to, string? fromTime, string? toTime, HistoryReader history, IUserDirectory directory, HttpContext http, CancellationToken ct) =>
        {
            try
            {
                var actor = (CurrentUser)http.Items[typeof(CurrentUser)]!;
                var range = HistoryReader.TimedRange(from, to, fromTime, toTime);
                var result = await history.ReadWindow(actor.Id, id, range.From, range.Until, ct);
                // A long-running history query must not return data after session/rights revocation.
                var current = await directory.FindEnabledAsync(actor.Id, ct);
                if (current == null || current.SessionVersion != actor.SessionVersion) return Results.Unauthorized();
                if (!UserRights.Parse(current.Rights.GetRawText()).Map.View) return Results.Forbid();
                return Results.Ok(result);
            }
            catch (ManagementException ex) { return Results.Json(new { message = ex.Message }, statusCode: ex.Status); }
        })
            .AllowApiKeys().WithTags("Monitoring").Produces<HistoryResult>();
        api.MapGet("/vehicles/{id:int}/geozone-history", async (int id, string from, string to, int? zoneId, GeozoneHistoryReader history, IUserDirectory directory, HttpContext http, CancellationToken ct) =>
        {
            try {
                var actor = (CurrentUser)http.Items[typeof(CurrentUser)]!;
                var result = await history.Read(actor.Id, id, from, to, zoneId, ct);
                var current = await directory.FindEnabledAsync(actor.Id, ct);
                if (current == null || current.SessionVersion != actor.SessionVersion) return Results.Unauthorized();
                if (!UserRights.Parse(current.Rights.GetRawText()).Map.View) return Results.Forbid();
                return Results.Ok(result);
            } catch (ManagementException ex) { return Results.Json(new { message = ex.Message }, statusCode: ex.Status); }
        })
            .RequireAuthorization("geozones.read").AllowApiKeys().WithTags("Monitoring").Produces<ZoneHistoryResult>();
        api.MapGet("/config", (IConfiguration configuration, HttpContext http) => {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(MapSources.Read(configuration));
        })
            .AllowApiKeys().WithTags("Monitoring").Produces<MapSourceConfig>();
    }
}
