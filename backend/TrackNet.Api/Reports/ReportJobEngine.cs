using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TrackNet.Api.Authentication;
using TrackNet.Api.Monitoring;
using TrackNet.Api.Users;
using TrackNet.Data;
namespace TrackNet.Api.Reports;

public interface IReportJobEngine
{
 Task Verify(ReportJob job,CancellationToken ct);
 Task<string> Calculate(ReportJob job,int vehicle,CancellationToken ct);
 byte[] Build(ReportRequest request,IEnumerable<string> parts,CancellationToken ct);
}
public sealed class ReportJobEngine(TrackNetDbContext db,IUserDirectory directory,GeozoneReport zones,TripReport trips,GeozoneStopReport stops,ModuleStateReport modules,SpeedingReport speeding):IReportJobEngine
{
    public byte[] Build(ReportRequest request,IEnumerable<string> parts,CancellationToken ct)=>Assemble(request,parts,ct);
    public static ReportRequest Validate(ReportRequest r)
    {
        if(r.Kind is not ("combined" or "stops" or "daily" or "summary" or "geozones" or "geozone-stops" or "module-state" or "speeding"))throw new ManagementException(400,"Невідомий вид звіту.");
        if(r.Kind=="speeding") SpeedingReport.ValidateLimit(r.MaxSpeed);
        var vehicles=GeozoneReport.ParseIds(string.Join(',',r.Vehicles??[]),50);
        var zoneIds=r.Kind is "geozones" or "geozone-stops"?GeozoneReport.ParseIds(string.Join(',',r.Zones??[]),100):[];
        if(r.Kind=="module-state")ModuleStateReport.ParseTime(r.At??"");
        else {HistoryReader.Range(r.From,r.To);if(r.Kind=="daily"&&r.From!=r.To)throw new ManagementException(400,"Для добового звіту оберіть один день.");}
        return r with {Vehicles=vehicles,Zones=zoneIds,MaxSpeed=r.Kind=="speeding"?r.MaxSpeed:null};
    }
    public async Task Authorize(int actor,CancellationToken ct,string kind, bool generating)
    {
        var user=await directory.FindEnabledAsync(actor,ct);
        var rights = user == null ? UserRights.Empty : UserRights.Parse(user.Rights.GetRawText());
        if(user==null || user.Username=="guest" || !rights.Reports.View || generating && !rights.Reports.Edit ||
           kind is "geozones" or "geozone-stops" or "summary" or "module-state" && !rights.Geozones.View ||
           kind == "module-state" && !rights.Modules.View)throw new ManagementException(403,"Недостатньо прав для звіту.");
    }
    public Task<string> Fingerprint(int actor,ReportRequest request,CancellationToken ct)=>Fingerprint(actor,request,ct,3);
    private async Task<string> Fingerprint(int actor,ReportRequest request,CancellationToken ct,int version, bool generating = true)
    {
        await Authorize(actor,ct,request.Kind,generating);
        var vehicles=await zones.Vehicles(actor,request.Vehicles).ToArrayAsync(ct);
        if(vehicles.Length!=request.Vehicles.Length)throw new ManagementException(404,"Транспорт більше недоступний.");
        var allZones=request.Kind=="module-state" || (version>=3&&request.Kind=="summary");
        var selectedZones=await db.Geozones.AsNoTracking().Where(z=>allZones || request.Zones!.Contains(z.Id)).OrderBy(z=>z.Id).Select(z=>new {z.Id,z.Name,z.Shapes}).ToArrayAsync(ct);
        if(!allZones && selectedZones.Length!=request.Zones!.Length)throw new ManagementException(404,"Геозону більше не знайдено.");
        var currentModules=request.Kind=="module-state"?await db.Vehicles.AsNoTracking().Where(v=>request.Vehicles.Contains(v.Id)).OrderBy(v=>v.Id).Select(v=>new CurrentModule(v.Id,v.ModuleId,v.Module==null?null:v.Module.SerialNo,v.Module==null?null:v.Module.Imei)).ToArrayAsync(ct):null;
        // Completed files retain their original layout. Revalidate old files against their
        // original metadata schema, never resume an old calculation with the new algorithm.
        object vehicleSnapshot=version>=3?vehicles:vehicles.Select(v=>new {v.Id,v.Name,v.LicenseNo,v.Brand,v.Type,v.Motorcade,v.WorkTime,v.Dept}).ToArray();
        var data=JsonSerializer.Serialize(new {Version=version,vehicles=vehicleSnapshot,selectedZones,currentModules},ReportJobStore.Json);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(data)));
    }
    public async Task Verify(ReportJob job,CancellationToken ct)
    {
        if(await Fingerprint(job.OwnerId,job.Request,ct,3,job.Status!="ready")==job.Fingerprint)return;
        if(job.Status=="ready"){
            var legacyVersion=job.Request.Kind=="stops"?2:1;
            if(await Fingerprint(job.OwnerId,job.Request,ct,legacyVersion,false)==job.Fingerprint)return;
        }
        throw new ManagementException(409,"Дані транспорту або геозон змінилися. Створіть новий звіт.");
    }
    public async Task<string> Calculate(ReportJob job,int vehicle,CancellationToken ct)
    {
        var r=job.Request;object result=r.Kind switch {
            "geozones"=>await zones.Read(job.OwnerId,r.From,r.To,[vehicle],r.Zones!,ct),
            "geozone-stops"=>await stops.Read(job.OwnerId,r.From,r.To,[vehicle],r.Zones!,ct),
            "module-state"=>await modules.Read(job.OwnerId,r.At!,[vehicle],ct),
            "speeding"=>await speeding.Read(job.OwnerId,r.From,r.To,[vehicle],SpeedingReport.ValidateLimit(r.MaxSpeed),ct),
            _=>await trips.Read(job.OwnerId,r.From,r.To,[vehicle],ct,r.Kind)
        };return JsonSerializer.Serialize(result,result.GetType(),ReportJobStore.Json);
    }
    public static byte[] Assemble(ReportRequest r,IEnumerable<string> parts,CancellationToken ct)
    {
        var data=parts.ToArray();
        T[] Parse<T>()=>data.Select(s=>JsonSerializer.Deserialize<T>(s,ReportJobStore.Json)!).ToArray();
        void Check(long points,int rows,int zoneCount=0){if(points>250000||rows>20000||points*zoneCount>5000000)throw new ManagementException(422,"Звіт завеликий. Скоротіть період або кількість об’єктів.");}
        switch(r.Kind){
            case "speeding":{
                var all=Parse<SpeedingReportData>();
                var limit=SpeedingReport.ValidateLimit(r.MaxSpeed);
                if(all.Any(p=>p.MaxSpeed!=limit||p.From!=r.From||p.To!=r.To))
                    throw new ManagementException(409,"Параметри проміжного звіту змінилися. Створіть новий звіт.");
                var vehicles=all.SelectMany(p=>p.Vehicles).OrderBy(v=>v.Vehicle.Id).ToArray();
                SpeedingReport.CheckSize(vehicles);
                return SpeedingReport.Excel(new(r.From,r.To,limit,vehicles),ct);
            }
            case "geozones":{
                var all=Parse<GeozoneReportData>();var totals=all.SelectMany(p=>p.Totals).ToArray();var rows=all.SelectMany(p=>p.Rows).OrderBy(p=>p.Event.Time).ThenBy(p=>p.Event.ZoneId).ThenBy(p=>p.Vehicle.Id).ToArray();Check(totals.Sum(t=>(long)t.Points),rows.Length,r.Zones!.Length);
                return GeozoneReport.Excel(new(r.From,r.To,all[0].Zones,totals,all.SelectMany(p=>p.SkippedZoneIds).Distinct().Order().ToArray(),rows),ct);
            }
            case "geozone-stops":{
                var all=Parse<ZoneStopReportData>();var quality=all.SelectMany(p=>p.Quality).ToArray();var rows=all.SelectMany(p=>p.Rows).OrderBy(p=>p.Begin).ThenBy(p=>p.Zone.Id).ThenBy(p=>p.Vehicle.Id).ToArray();Check(quality.Sum(t=>(long)t.Points),rows.Length,r.Zones!.Length);
                return GeozoneStopReport.Excel(new(r.From,r.To,all[0].Zones,rows,all.SelectMany(p=>p.Totals).ToArray(),quality,all.SelectMany(p=>p.SkippedZoneIds).Distinct().Order().ToArray()),ct);
            }
            case "module-state":{
                var all=Parse<ModuleStateData>();return ModuleStateReport.Excel(new(all[0].At,all.SelectMany(p=>p.Rows).ToArray(),all.SelectMany(p=>p.SkippedZoneIds).Distinct().Order().ToArray()),ct);
            }
            default:{
                var all=Parse<TripReportData>();var totals=all.SelectMany(p=>p.Totals).ToArray();var rows=all.SelectMany(p=>p.Rows).OrderBy(p=>p.Begin).ThenBy(p=>p.Vehicle.Id).ThenBy(p=>p.Kind).ToArray();Check(totals.Sum(t=>(long)t.Points),rows.Length);
                return TripReport.Excel(new(r.From,r.To,rows,totals,r.Kind,all.SelectMany(p=>p.Summary??[]).ToArray()),ct);
            }
        }
    }
}

public sealed class ReportJobWorker(IServiceScopeFactory scopes,ReportJobStore store,ILogger<ReportJobWorker> logger):BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if(!store.IsConfigured)return;
        while(!stoppingToken.IsCancellationRequested){
            try {
                var worker=Guid.NewGuid();var job=await store.Claim(worker,stoppingToken);
                if(job==null){await Task.Delay(1000,stoppingToken);continue;}
                await Run(job,worker,stoppingToken);
            }catch(OperationCanceledException)when(stoppingToken.IsCancellationRequested){break;}
            catch(Exception ex){logger.LogError(ex,"Report queue temporarily unavailable");await Task.Delay(3000,stoppingToken);}
        }
    }
    private async Task Run(ReportJob job,Guid worker,CancellationToken stopping)
    {
        using var cancellation=CancellationTokenSource.CreateLinkedTokenSource(stopping);
        var heartbeat=Heartbeat(job.Id,worker,cancellation);
        try{
            await using var scope=scopes.CreateAsyncScope();var engine=scope.ServiceProvider.GetRequiredService<IReportJobEngine>();var ct=cancellation.Token;
            await engine.Verify(job,ct);var parts=await store.Parts(job.Id,ct);
            foreach(var vehicle in job.Request.Vehicles){
                if(parts.ContainsKey(vehicle))continue;
                await engine.Verify(job,ct);
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(TimeSpan.FromMinutes(5));
                var data=await engine.Calculate(job,vehicle,deadline.Token);
                await store.SavePart(job.Id,worker,vehicle,data,ct);parts[vehicle]=data;
            }
            await engine.Verify(job,ct);await store.Assembling(job.Id,worker,ct);
            var file=engine.Build(job.Request,job.Request.Vehicles.Select(id=>parts[id]),ct);
            await engine.Verify(job,ct);ct.ThrowIfCancellationRequested();
            await store.Finish(job.Id,worker,file,$"{job.Request.Kind}-{job.Id:N}.xlsx",ct);
        }catch(OperationCanceledException){
            if(stopping.IsCancellationRequested){using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(3));await store.Release(job.Id,worker,deadline.Token);}
            else if(!cancellation.IsCancellationRequested)await store.Fail(job.Id,worker,"Перевищено час обробки автомобіля. Скоротіть період.",stopping);
        }catch(ManagementException ex){await store.Fail(job.Id,worker,ex.Message,stopping);}
        catch(Exception ex){logger.LogError(ex,"Report job {JobId} failed",job.Id);await store.Fail(job.Id,worker,"Не вдалося сформувати звіт. Спробуйте створити новий.",stopping);}
        finally{await cancellation.CancelAsync();await heartbeat;}
    }
    private async Task Heartbeat(Guid id,Guid worker,CancellationTokenSource cancellation)
    {
        try {while(!cancellation.IsCancellationRequested){await Task.Delay(1000,cancellation.Token);if(!await store.Renew(id,worker,cancellation.Token)){await cancellation.CancelAsync();return;}}}
        catch(OperationCanceledException){}
        catch(Exception ex){logger.LogWarning(ex,"Lost report lease {JobId}",id);await cancellation.CancelAsync();}
    }
}
