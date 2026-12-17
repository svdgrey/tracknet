using TrackNet.Api.Monitoring;
using Microsoft.AspNetCore.Antiforgery;
using TrackNet.Api.Authentication;
using TrackNet.Api.Users;
using Microsoft.EntityFrameworkCore;
using TrackNet.Api.Vehicles;
using TrackNet.Data;
namespace TrackNet.Api.Reports;
public static class ReportJobEndpoints
{
    public static void AddReportJobs(this IServiceCollection services){services.AddScoped<TrackNet.Api.Monitoring.SpeedingReport>();services.AddSingleton<ReportJobStore>();services.AddScoped<ReportJobEngine>();services.AddScoped<IReportJobEngine>(p=>p.GetRequiredService<ReportJobEngine>());services.AddHostedService<ReportJobWorker>();}
    internal sealed record ReportOptions(VehicleOption[] Vehicles, VehicleGroupRow[] Groups, VehicleMembership[] Memberships, NamedItem[] Geozones);

    public static void MapReportJobs(this WebApplication app)
    {
        var api=app.MapGroup("/api/report-jobs").RequireAuthorization("reports.read");
        api.AddEndpointFilter(async(context,next)=>{
            var http=context.HttpContext;http.Response.Headers.CacheControl="no-store";
            try{
                var actor=(CurrentUser)http.Items[typeof(CurrentUser)]!;
                var current=await http.RequestServices.GetRequiredService<IUserDirectory>().FindEnabledAsync(actor.Id,http.RequestAborted);
                if(current==null||current.SessionVersion!=actor.SessionVersion)return Results.Unauthorized();
                var rights = UserRights.Parse(current.Rights.GetRawText()).Reports;
                if(current.Username=="guest" || !rights.View || (http.Request.Method == "POST" && !rights.Edit)
                    || (http.Request.Method == "DELETE" && !rights.Delete)) return Results.Forbid();
                if(http.Request.Method!="GET")await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateBrowserRequestAsync(http);
                return await next(context);
            }catch(AntiforgeryValidationException){return Results.BadRequest(new {message="Оновіть сторінку і повторіть дію."});}
            catch(ManagementException ex){return Results.Json(new {message=ex.Message},statusCode:ex.Status);}
        });
        api.MapGet("/options", async (TrackNetDbContext db, VehicleReader reader, HttpContext http, CancellationToken ct) =>
        {
            var actor = (CurrentUser)http.Items[typeof(CurrentUser)]!;
            var vehicles = reader.VisibleVehicles(actor.Id);
            var groups = reader.VisibleGroups(actor.Id);
            var links = db.VehicleGroupLinks.Where(l => vehicles.Any(v => v.Id == l.VehicleId) &&
                groups.Any(g => g.Id == l.GroupId));
            var rights = UserRights.Parse(actor.Rights.GetRawText());
            VehicleOption[] options;
            if (rights.Map.View || rights.Vehicles.View)
            {
                var pattern = await VehicleTreeLabel.Pattern(db, actor.Id, ct);
                var rows = await VehicleTreeLabel.Rows(vehicles, rights.Modules.View)
                    .Select(row => new { row.Vehicle.Id, row.Vehicle.Name, row.Vehicle.LicenseNo, row.Values }).ToArrayAsync(ct);
                options = rows.Select(row => new VehicleOption(row.Id, row.Name, VehicleTreeLabel.SearchValues(row.Values),
                        VehicleTreeLabel.Format(pattern, row.Values), row.LicenseNo)).ToArray();
            }
            else options = await VehicleReader.Options(vehicles, false, ct);
            return Results.Ok(new ReportOptions(
                options,
                await reader.Groups(actor.Id, ct),
                await links.Select(l => new VehicleMembership(l.VehicleId, l.GroupId)).Distinct().ToArrayAsync(ct),
                rights.Geozones.View
                    ? await db.Geozones.OrderBy(g => g.Name).Select(g => new NamedItem(g.Id, g.Name)).ToArrayAsync(ct) : []));
        }).AllowApiKeys().WithTags("Report jobs").Produces<ReportOptions>();
        api.MapGet("",async(int? offset,ReportJobStore store,HttpContext http,CancellationToken ct)=>Results.Ok((await store.List(((CurrentUser)http.Items[typeof(CurrentUser)]!).Id,Math.Clamp(offset??0,0,1000000),ct)).Select(Public)))
            .AllowApiKeys().WithTags("Report jobs").Produces<JobStatus[]>();
        api.MapPost("",async(CreateReport input,ReportJobEngine engine,ReportJobStore store,HttpContext http,CancellationToken ct)=>{
            if(input.Id==Guid.Empty||input.Request==null)throw new ManagementException(400,"Некоректний запит.");
            var actor=((CurrentUser)http.Items[typeof(CurrentUser)]!).Id;var request=ReportJobEngine.Validate(input.Request);var fingerprint=await engine.Fingerprint(actor,request,ct);
            await store.Create(input.Id,actor,request,fingerprint,ct);return Results.Accepted($"/api/report-jobs/{input.Id}",Public(await store.Get(input.Id,actor,ct)));
        })
            .AllowApiKeys().WithTags("Report jobs").Produces<JobStatus>(202);
        api.MapGet("/{id:guid}",async(Guid id,ReportJobStore store,HttpContext http,CancellationToken ct)=>Results.Ok(Public(await store.Get(id,((CurrentUser)http.Items[typeof(CurrentUser)]!).Id,ct))))
            .AllowApiKeys().WithTags("Report jobs").Produces<JobStatus>();
        api.MapDelete("/{id:guid}",async(Guid id,ReportJobStore store,HttpContext http,CancellationToken ct)=>{await store.Delete(id,((CurrentUser)http.Items[typeof(CurrentUser)]!).Id,ct);return Results.NoContent();})
            .AllowApiKeys().WithTags("Report jobs").Produces(204);
        api.MapPost("/{id:guid}/cancel",async(Guid id,ReportJobStore store,HttpContext http,CancellationToken ct)=>{await store.Cancel(id,((CurrentUser)http.Items[typeof(CurrentUser)]!).Id,ct);return Results.NoContent();})
            .AllowApiKeys().WithTags("Report jobs").Produces(204);
        api.MapGet("/{id:guid}/file",async(Guid id,ReportJobStore store,ReportJobEngine engine,HttpContext http,CancellationToken ct)=>{
            var actor=((CurrentUser)http.Items[typeof(CurrentUser)]!).Id;var job=await store.Get(id,actor,ct);await engine.Verify(job,ct);var bytes=await store.Download(id,actor,ct);await engine.Verify(job,ct);
            return Results.File(bytes,"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",job.FileName);
        })
            .AllowApiKeys().WithTags("Report jobs");
    }
    private static object Public(ReportJob j)=>new {j.Id,j.Request,j.Status,j.CreatedAt,j.UpdatedAt,j.Completed,j.Total,j.Stage,j.Error,j.FileName,j.FileSize,Progress=j.Status=="ready"?100:j.Completed*90/Math.Max(1,j.Total)};
}
