using Microsoft.AspNetCore.Antiforgery;
using TrackNet.Api.Authentication;
using TrackNet.Api.Users;

namespace TrackNet.Api.SavedRoutes;

public static class RoutingEndpoints
{
    public static void AddRoadRouting(this IServiceCollection services) {
        services.AddScoped<RouteOptimization>();
        services.AddScoped<GpsRouteOptimization>();
        services.AddHttpClient<TrackMatching>(client=>{client.Timeout=TimeSpan.FromSeconds(20);client.MaxResponseContentBufferSize=8_000_000;}).ConfigurePrimaryHttpMessageHandler(()=>new HttpClientHandler{AllowAutoRedirect=false});
        services.AddHttpClient<OsrmClient>(client =>
    {
        client.Timeout = TimeSpan.FromSeconds(15);
        client.MaxResponseContentBufferSize = 8_000_000;
    }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
    }

    public static void MapRoadRouting(this WebApplication app)
    {
        app.MapPost("/api/routing/optimize",async(RoadRequest input,RouteOptimization optimizer,IUserDirectory directory,IAntiforgery antiforgery,HttpContext http,CancellationToken ct)=>{
            http.Response.Headers.CacheControl="no-store";
            try{
                try{await antiforgery.ValidateBrowserRequestAsync(http);}catch(AntiforgeryValidationException){return Results.BadRequest(new{message="Оновіть сторінку та повторіть спробу."});}
                var actor=(CurrentUser)http.Items[typeof(CurrentUser)]!;
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(TimeSpan.FromMinutes(2));
                var result=await optimizer.Optimize(input,deadline.Token);
                var current=await directory.FindEnabledAsync(actor.Id,ct);
                if(current==null||current.SessionVersion!=actor.SessionVersion)return Results.Unauthorized();
                var rights=UserRights.Parse(current.Rights.GetRawText()).Routes;
                if(!rights.View||!rights.Edit)return Results.Forbid();
                return Results.Ok(result);
            }catch(OperationCanceledException)when(!ct.IsCancellationRequested){return Results.Json(new{message="Оптимізація перевищила час очікування. Маршрут не змінено."},statusCode:504);}
            catch(ManagementException ex){return Results.Json(new{message=ex.Message},statusCode:ex.Status);}
        }).RequireAuthorization("routes.edit")
            .AllowApiKeys().WithTags("Routing").Produces<OptimizationResult>();
        app.MapPost("/api/routing/optimize-track",async (GpsOptimizationRequest input,GpsRouteOptimization optimizer,TrackNet.Api.Vehicles.VehicleReader vehicles,IUserDirectory directory,IAntiforgery antiforgery,HttpContext http,CancellationToken ct)=>{
            http.Response.Headers.CacheControl="no-store";
            try{
                try{await antiforgery.ValidateBrowserRequestAsync(http);}catch(AntiforgeryValidationException){return Results.BadRequest(new{message="Оновіть сторінку та повторіть спробу."});}
                if(input.Track.ValueKind!=System.Text.Json.JsonValueKind.Object||!input.Track.TryGetProperty("kind",out var kind)||kind.GetString()!="gps-track")return Results.BadRequest(new{message="Оберіть GPS-трек."});
                RouteWaypoints.Validate(input.Track.GetRawText());
                var vehicleId=input.Track.GetProperty("source").GetProperty("vehicleId").GetInt32();
                var actor=(CurrentUser)http.Items[typeof(CurrentUser)]!;
                if(!await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AnyAsync(vehicles.VisibleVehicles(actor.Id),v=>v.Id==vehicleId,ct))return Results.NotFound();
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(TimeSpan.FromMinutes(2));
                var result=await optimizer.Optimize(input.Track,deadline.Token);
                var current=await directory.FindEnabledAsync(actor.Id,ct);
                if(current==null||current.SessionVersion!=actor.SessionVersion)return Results.Unauthorized();
                var rights=UserRights.Parse(current.Rights.GetRawText()).Routes;
                if(!rights.View||!rights.Edit)return Results.Forbid();
                if(!await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AnyAsync(vehicles.VisibleVehicles(actor.Id),v=>v.Id==vehicleId,ct))return Results.NotFound();
                return Results.Ok(result);
            }catch(OperationCanceledException)when(!ct.IsCancellationRequested){return Results.Json(new{message="Перевищено час оптимізації. Оригінал не змінено."},statusCode:504);}
            catch(ManagementException ex){return Results.Json(new{message=ex.Message},statusCode:ex.Status);}
        }).RequireAuthorization("routes.edit")
            .AllowApiKeys().WithTags("Routing").Produces<EditableGpsRoute>();
        app.MapPost("/api/routing/match",async (MatchRequest input,TrackMatching matching,TrackNet.Api.Vehicles.VehicleReader vehicles,IUserDirectory directory,IAntiforgery antiforgery,HttpContext http,CancellationToken ct)=>{
            http.Response.Headers.CacheControl="no-store";
            try{
                try{await antiforgery.ValidateBrowserRequestAsync(http);}catch(AntiforgeryValidationException){return Results.BadRequest(new{message="Оновіть сторінку та повторіть спробу."});}
                if(input.Track.ValueKind!=System.Text.Json.JsonValueKind.Object||!input.Track.TryGetProperty("kind",out var kind)||kind.GetString()!="gps-track")return Results.BadRequest(new{message="Оберіть GPS-трек."});
                RouteWaypoints.Validate(input.Track.GetRawText());
                var vehicleId=input.Track.GetProperty("source").GetProperty("vehicleId").GetInt32();
                var actor=(CurrentUser)http.Items[typeof(CurrentUser)]!;
                if(!await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AnyAsync(vehicles.VisibleVehicles(actor.Id),v=>v.Id==vehicleId,ct))return Results.NotFound();
                var result=await matching.Match(input,ct);
                var current=await directory.FindEnabledAsync(actor.Id,ct);
                if(current==null||current.SessionVersion!=actor.SessionVersion)return Results.Unauthorized();
                var rights=UserRights.Parse(current.Rights.GetRawText()).Routes;
                if(!rights.View||!rights.Edit)return Results.Forbid();
                if(!await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AnyAsync(vehicles.VisibleVehicles(actor.Id),v=>v.Id==vehicleId,ct))return Results.NotFound();
                return Results.Ok(result);
            }catch(ManagementException ex){return Results.Json(new{message=ex.Message},statusCode:ex.Status);}
        }).RequireAuthorization("routes.edit")
            .AllowApiKeys().WithTags("Routing").Produces<MatchResult>();
        app.MapPost("/api/routing/route", async (RoadRequest input, OsrmClient osrm, IUserDirectory directory, IAntiforgery antiforgery, HttpContext http, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            try
            {
                try { await antiforgery.ValidateBrowserRequestAsync(http); }
                catch (AntiforgeryValidationException) { return Results.BadRequest(new { message = "Оновіть сторінку та повторіть спробу." }); }
                var actor = (CurrentUser)http.Items[typeof(CurrentUser)]!;
                var result = await osrm.Calculate(input, ct);
                var current = await directory.FindEnabledAsync(actor.Id, ct);
                if (current == null || current.SessionVersion != actor.SessionVersion) return Results.Unauthorized();
                if (!UserRights.Parse(current.Rights.GetRawText()).Routes.View) return Results.Forbid();
                return Results.Ok(result);
            }
            catch (ManagementException ex) { return Results.Json(new { message = ex.Message }, statusCode: ex.Status); }
        }).RequireAuthorization("routes.read")
            .AllowApiKeys().WithTags("Routing").Produces<RoadResult>();
    }
}
