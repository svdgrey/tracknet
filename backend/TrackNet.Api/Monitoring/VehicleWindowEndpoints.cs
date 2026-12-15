using Microsoft.EntityFrameworkCore;
using TrackNet.Api.Authentication;
using TrackNet.Api.SavedRoutes;
using TrackNet.Api.Users;
using TrackNet.Api.Vehicles;
using TrackNet.Data;

namespace TrackNet.Api.Monitoring;

public static class VehicleWindowEndpoints
{
    public static void MapVehicleWindows(this WebApplication app)
    {
        var api=app.MapGroup("/api/monitoring/vehicles").RequireAuthorization("map.read");
        api.AddEndpointFilter(async (context,next)=>{context.HttpContext.Response.Headers.CacheControl="no-store";return await next(context);});
        api.MapGet("/{id:int}/history/address",async (int id,DateTime time,VehicleReader reader,PositionReader positions,NominatimClient geocoder,IUserDirectory directory,HttpContext http,CancellationToken ct)=>{
            if(time.Kind!=DateTimeKind.Unspecified)return Results.BadRequest();
            var actor=(CurrentUser)http.Items[typeof(CurrentUser)]!;
            var denied=await Recheck(actor,id,reader,directory,ct);if(denied is not null)return denied;
            var last=await positions.ReadLastAsync(id,time,ct);
            string? address=null;
            // Never accept client coordinates or silently use an earlier/ambiguous position.
            if(!last.Ambiguous && last.Point is { } point && point.Time==time &&
                point.Latitude is >= -90 and <=90 && point.Longitude is >= -180 and <=180)
                address=await geocoder.Reverse(point.Latitude.Value,point.Longitude.Value,ct);
            denied=await Recheck(actor,id,reader,directory,ct);
            return denied??Results.Ok(new {address});
        })
            .AllowApiKeys().WithTags("Monitoring").Produces<HistoricalAddress>();
        api.MapGet("/{id:int}/address",async (int id,VehicleReader reader,NominatimClient geocoder,IUserDirectory directory,HttpContext http,CancellationToken ct)=>{
            var actor=(CurrentUser)http.Items[typeof(CurrentUser)]!;
            var vehicle=await reader.VisibleVehicles(actor.Id).Where(v=>v.Id==id).Select(v=>new {v.Latitude,v.Longitude}).SingleOrDefaultAsync(ct);
            if(vehicle is null)return Results.NotFound();
            string? address=null;
            if(vehicle.Latitude is >= -90 and <=90 && vehicle.Longitude is >= -180 and <=180)
                address=await geocoder.Reverse(vehicle.Latitude.Value,vehicle.Longitude.Value,ct);
            var denied=await Recheck(actor,id,reader,directory,ct);
            return denied??Results.Ok(new {vehicle.Latitude,vehicle.Longitude,address});
        })
            .AllowApiKeys().WithTags("Monitoring").Produces<VehicleAddress>();
        api.MapGet("/{id:int}/photo",async (int id,VehicleEditor editor,VehicleReader reader,IUserDirectory directory,HttpContext http,CancellationToken ct)=>{
            try {
                var actor=(CurrentUser)http.Items[typeof(CurrentUser)]!;
                var photo=await editor.ReadPhoto(actor.Id,id,ct);
                var denied=await Recheck(actor,id,reader,directory,ct);if(denied is not null)return denied;
                http.Response.Headers["X-Content-Type-Options"]="nosniff";
                return photo is null?Results.NoContent():Results.File(photo.Value.Bytes,photo.Value.ContentType);
            } catch(ManagementException ex){return Results.Json(new {message=ex.Message},statusCode:ex.Status);}
        })
            .AllowApiKeys().WithTags("Monitoring").Produces(200).Produces(204);
    }
    private static async Task<IResult?> Recheck(CurrentUser actor,int id,VehicleReader reader,IUserDirectory directory,CancellationToken ct)
    {
        var current=await directory.FindEnabledAsync(actor.Id,ct);
        if(current is null || current.SessionVersion!=actor.SessionVersion)return Results.Unauthorized();
        if(!UserRights.Parse(current.Rights.GetRawText()).Map.View)return Results.Forbid();
        return await reader.VisibleVehicles(actor.Id).AnyAsync(v=>v.Id==id,ct)?null:Results.NotFound();
    }
}
