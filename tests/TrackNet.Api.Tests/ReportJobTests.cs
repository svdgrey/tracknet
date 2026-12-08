using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ClosedXML.Excel;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Microsoft.EntityFrameworkCore;
using TrackNet.Api.Authentication;
using TrackNet.Api.Vehicles;
using TrackNet.Api.SavedRoutes;
using TrackNet.Data;
using TrackNet.Api;
using TrackNet.Api.Reports;
using TrackNet.Api.Monitoring;
using TrackNet.Api.Users;
using Xunit;
namespace TrackNet.Api.Tests;

[Collection("Database")]
public sealed class ReportJobTests
{
 [Fact]
 public void RequestValidationRetainsExistingLimits(){
  Assert.Throws<ManagementException>(()=>ReportJobEngine.Validate(new("unknown",[1],"2026-11-01","2026-11-01")));
  Assert.Throws<ManagementException>(()=>ReportJobEngine.Validate(new("combined",[],"2026-11-01","2026-11-01")));
  Assert.Throws<ManagementException>(()=>ReportJobEngine.Validate(new("daily",[1],"2026-11-01","2026-11-02")));
  Assert.Throws<ManagementException>(()=>ReportJobEngine.Validate(new("geozones",[1],"2026-11-01","2026-11-01",[])));
  Assert.Throws<ManagementException>(()=>ReportJobEngine.Validate(new("module-state",[1],"","",[],"not-a-date")));
  Assert.Equal(new[]{1,2},ReportJobEngine.Validate(new("combined",[2,1,2],"2026-11-01","2026-11-02")).Vehicles);
 }
 [Fact]
 public void CheckpointAssemblyKeepsBothVehiclesAndAggregateLimits(){
  var a=new ReportVehicle(1,"First",null,"First",null,null);var b=a with {Id=2,Name="Second",Brand="Second"};
  TripReportData Part(ReportVehicle vehicle,int points)=>new("2026-11-01","2026-11-01",[],[new(vehicle,0,0,0,0,0,points,0,0)]);
  string Json(TripReportData data)=>JsonSerializer.Serialize(data,ReportJobStore.Json);
  var request=new ReportRequest("combined",[1,2],"2026-11-01","2026-11-01",[]);
  var file=ReportJobEngine.Assemble(request,[Json(Part(a,100)),Json(Part(b,200))],default);
  using var book=new XLWorkbook(new MemoryStream(file));Assert.Equal(2,book.Worksheets.Count);
  Assert.Contains(book.Worksheet("Події 1").CellsUsed(),c=>c.GetString()=="First");
  Assert.Contains(book.Worksheet("Події 2").CellsUsed(),c=>c.GetString()=="Second");
  Assert.Throws<ManagementException>(()=>ReportJobEngine.Assemble(request,[Json(Part(a,200000)),Json(Part(b,200000))],default));
 }
 [RestoredDatabaseFact]
 public async Task ReportsRecheckCurrentRightsVisibilityAndMetadata(){
  await using var source=NpgsqlDataSource.Create(Environment.GetEnvironmentVariable("TRACKNET_TEST_CONNECTION")!);
  await using var db=new TrackNetDbContext(new DbContextOptionsBuilder<TrackNetDbContext>().UseNpgsql(source).Options);
  var actor=await db.Principals.Where(p=>p.Enabled&&p.Group!=null&&p.Group.System).Select(p=>p.Id).FirstAsync();
  var user=await new UserDirectory(db).FindEnabledAsync(actor,default);var directory=new MutableDirectory {User=user};
  var visibility=new VehicleReader(db);var positions=new PositionReader(source);var access=new GeozoneReport(db,visibility,new GeozoneHistoryReader(db,visibility,positions));
  using var http=new HttpClient();var geocoder=new NominatimClient(http,new ConfigurationBuilder().Build());
  var engine=new ReportJobEngine(db,directory,access,new TripReport(new HistoryReader(visibility,positions),access,geocoder),new GeozoneStopReport(db,positions,access),new ModuleStateReport(db,visibility,access,positions),new SpeedingReport(new HistoryReader(visibility,positions),access));
  var vehicle=await visibility.VisibleVehicles(actor).Select(v=>v.Id).FirstAsync();var request=ReportJobEngine.Validate(new("combined",[vehicle],"2001-12-15","2001-12-15"));
  var fingerprint=await engine.Fingerprint(actor,request,default);var job=new ReportJob(Guid.NewGuid(),actor,request,fingerprint,"ready",DateTime.UtcNow,DateTime.UtcNow,1,1,"ready",null,"test.xlsx",100);
  await engine.Verify(job,default);
  Assert.Equal(409,(await Assert.ThrowsAsync<ManagementException>(()=>engine.Verify(job with {Fingerprint="old-metadata"},default))).Status);
  Assert.Equal(404,(await Assert.ThrowsAsync<ManagementException>(()=>engine.Fingerprint(actor,request with {Vehicles=[int.MaxValue]},default))).Status);
  directory.User=user! with {Rights=JsonSerializer.Deserialize<JsonElement>("{}")};Assert.Equal(403,(await Assert.ThrowsAsync<ManagementException>(()=>engine.Verify(job,default))).Status);
  directory.User=null;Assert.Equal(403,(await Assert.ThrowsAsync<ManagementException>(()=>engine.Verify(job,default))).Status);
 }
 private sealed class MutableDirectory:IUserDirectory {public CurrentUser? User;public Task<CurrentUser?> FindEnabledAsync(int id,CancellationToken ct)=>Task.FromResult(User);}
 [ManagementDatabaseFact]
 public async Task PersistentQueueRecoversCheckpointsFencesWorkersCancelsAndKeepsFiles(){
  var connection=Environment.GetEnvironmentVariable("TRACKNET_TEST_CONNECTION")!;var schema="reports_test_"+Guid.NewGuid().ToString("N");
  await using var admin=NpgsqlDataSource.Create(connection);
  await using(var cmd=admin.CreateCommand($"CREATE SCHEMA {schema}"))await cmd.ExecuteNonQueryAsync();
  try{
   var testConnection=new NpgsqlConnectionStringBuilder(connection){SearchPath=schema}.ConnectionString;
   var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{{"ConnectionStrings:tracknet",testConnection}}).Build();
   await using var database=new LegacyDatabase(config);var store=new ReportJobStore(database);var request=new ReportRequest("combined",[1,2],"2026-11-01","2026-11-01",[]);
   var id=Guid.NewGuid();await store.Create(id,100,request,"fingerprint",default);await store.Create(id,100,request,"fingerprint",default);Assert.Single(await store.List(100,0,default));
   await Assert.ThrowsAsync<ManagementException>(()=>store.Get(id,101,default));await Assert.ThrowsAsync<ManagementException>(()=>store.Cancel(id,101,default));
   var first=Guid.NewGuid();Assert.NotNull(await store.Claim(first,default));Assert.Null(await store.Claim(Guid.NewGuid(),default));
   await store.SavePart(id,first,1,"{\"checkpoint\":1}",default);
   // Simulate a killed process: stored lease expires, new store/process claims the same job.
   await using(var cmd=database.Source!.CreateCommand("UPDATE report_job SET lease_until=now()-interval '1 second' WHERE id=$1")){cmd.Parameters.AddWithValue(id);await cmd.ExecuteNonQueryAsync();}
   var restarted=new ReportJobStore(database);var second=Guid.NewGuid();var resumed=await restarted.Claim(second,default);Assert.Equal(id,resumed!.Id);Assert.Equal(1,resumed.Completed);Assert.Single(await restarted.Parts(id,default));
   Assert.False(await store.Renew(id,first,default));await Assert.ThrowsAsync<OperationCanceledException>(()=>store.SavePart(id,first,2,"{}",default));
   await Assert.ThrowsAsync<OperationCanceledException>(()=>store.Finish(id,first,[1],"wrong.xlsx",default));
   await restarted.SavePart(id,second,2,"{}",default);await restarted.Finish(id,second,[1,2,3],"report.xlsx",default);
   var afterRestart=new ReportJobStore(database);Assert.Equal("ready",(await afterRestart.Get(id,100,default)).Status);Assert.Equal(new byte[]{1,2,3},await afterRestart.Download(id,100,default));await Assert.ThrowsAsync<ManagementException>(()=>afterRestart.Download(id,101,default));
   var cancelled=Guid.NewGuid();await store.Create(cancelled,100,request,"fingerprint",default);var worker=Guid.NewGuid();Assert.NotNull(await store.Claim(worker,default));await store.Cancel(cancelled,100,default);Assert.False(await store.Renew(cancelled,worker,default));
   await Assert.ThrowsAsync<OperationCanceledException>(()=>store.Finish(cancelled,worker,[1],"cancelled.xlsx",default));Assert.Null(await store.Claim(Guid.NewGuid(),default));Assert.Equal("cancelled",(await store.Get(cancelled,100,default)).Status);
   var queued=Guid.NewGuid();await store.Create(queued,100,request,"fingerprint",default);await store.Cancel(queued,100,default);Assert.Null(await store.Claim(Guid.NewGuid(),default));
   // Stop a real background worker between vehicles, then start a new worker over the persisted queue.
   var resumable=Guid.NewGuid();await store.Create(resumable,100,request,"fingerprint",default);
   var engine1=new PausingEngine();using var provider1=new ServiceCollection().AddSingleton<IReportJobEngine>(engine1).BuildServiceProvider();
   using(var service=new ReportJobWorker(provider1.GetRequiredService<IServiceScopeFactory>(),store,NullLogger<ReportJobWorker>.Instance)){
    await service.StartAsync(default);await engine1.SecondStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
    Assert.Equal(1,(await store.Get(resumable,100,default)).Completed);await service.StopAsync(default);
   }
   Assert.Equal("queued",(await store.Get(resumable,100,default)).Status);
   var engine2=new PausingEngine {Pause=false};using var provider2=new ServiceCollection().AddSingleton<IReportJobEngine>(engine2).BuildServiceProvider();
   using(var service=new ReportJobWorker(provider2.GetRequiredService<IServiceScopeFactory>(),store,NullLogger<ReportJobWorker>.Instance)){
    await service.StartAsync(default);using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));
    while((await store.Get(resumable,100,deadline.Token)).Status!="ready")await Task.Delay(50,deadline.Token);
    await service.StopAsync(default);
   }
   Assert.Equal(new[]{2},engine2.Calculated);Assert.Equal(new byte[]{4,5,6},await store.Download(resumable,100,default));
   await Assert.ThrowsAsync<ManagementException>(()=>store.Delete(id,101,default));
   await store.Delete(id,100,default);Assert.Empty(await store.Parts(id,default));
   await Assert.ThrowsAsync<ManagementException>(()=>store.Get(id,100,default));await Assert.ThrowsAsync<ManagementException>(()=>store.Download(id,100,default));
   var deleting=Guid.NewGuid();await store.Create(deleting,100,request,"fingerprint",default);var deletingWorker=Guid.NewGuid();Assert.NotNull(await store.Claim(deletingWorker,default));
   await store.SavePart(deleting,deletingWorker,1,"{}",default);await store.Delete(deleting,100,default);
   Assert.Empty(await store.Parts(deleting,default));Assert.False(await store.Renew(deleting,deletingWorker,default));
   await Assert.ThrowsAsync<OperationCanceledException>(()=>store.SavePart(deleting,deletingWorker,2,"{}",default));
   await Assert.ThrowsAsync<OperationCanceledException>(()=>store.Finish(deleting,deletingWorker,[1],"deleted.xlsx",default));
   Assert.Null(await store.Claim(Guid.NewGuid(),default));
   var claims=Enumerable.Range(0,4).Select(_=>Guid.NewGuid()).ToArray();foreach(var job in claims)await store.Create(job,100,request,"fingerprint",default);
   var workers=await Task.WhenAll(Enumerable.Range(0,4).Select(_=>store.Claim(Guid.NewGuid(),default)));Assert.Equal(4,workers.Select(j=>j!.Id).Distinct().Count());
  }finally{await using var drop=admin.CreateCommand($"DROP SCHEMA {schema} CASCADE");await drop.ExecuteNonQueryAsync();}
 }
 private sealed class PausingEngine:IReportJobEngine {
  public bool Pause=true;public readonly List<int> Calculated=[];public readonly TaskCompletionSource SecondStarted=new(TaskCreationOptions.RunContinuationsAsynchronously);
  public Task Verify(ReportJob job,CancellationToken ct)=>Task.CompletedTask;
  public async Task<string> Calculate(ReportJob job,int vehicle,CancellationToken ct){Calculated.Add(vehicle);if(vehicle==2&&Pause){SecondStarted.TrySetResult();await Task.Delay(Timeout.Infinite,ct);}return "{}";}
  public byte[] Build(ReportRequest request,IEnumerable<string> parts,CancellationToken ct){Assert.Equal(2,parts.Count());return [4,5,6];}
 }
}
