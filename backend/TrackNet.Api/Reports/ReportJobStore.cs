using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using TrackNet.Api.Users;
namespace TrackNet.Api.Reports;

public sealed record ReportRequest(string Kind, int[] Vehicles, string From, string To, int[]? Zones = null, string? At = null, int? MaxSpeed = null);
public sealed record CreateReport(Guid Id, ReportRequest Request);
public sealed record ReportJob(Guid Id, int OwnerId, ReportRequest Request, string Fingerprint, string Status, DateTime CreatedAt, DateTime UpdatedAt, int Completed, int Total, string Stage, string? Error, string? FileName, long FileSize);
public sealed class ReportJobStore(LegacyDatabase database)
{
    private readonly SemaphoreSlim schemaLock = new(1);
    private bool ready;
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public bool IsConfigured=>database.Source!=null;
    private NpgsqlDataSource Source => database.Source ?? throw new InvalidOperationException("Report database is not configured.");
    public async Task Ensure(CancellationToken ct)
    {
        if(ready)return;
        await schemaLock.WaitAsync(ct);
        try {
            if(ready)return;
            await using var connection=await Source.OpenConnectionAsync(ct);
            await using var transaction=await connection.BeginTransactionAsync(ct);
            await using(var guard=new NpgsqlCommand("SELECT pg_advisory_xact_lock(732817, 1)",connection,transaction))await guard.ExecuteNonQueryAsync(ct);
            await using var command=new NpgsqlCommand(Schema,connection,transaction);await command.ExecuteNonQueryAsync(ct);
            await transaction.CommitAsync(ct);ready=true;
        } finally {schemaLock.Release();}
    }
    private const string Columns="id,owner_id,request::text,fingerprint,status,created_at,updated_at,completed,total,stage,error,file_name,COALESCE(octet_length(file),0)::bigint";
    private static ReportJob Read(NpgsqlDataReader r)=>new(r.GetGuid(0),r.GetInt32(1),JsonSerializer.Deserialize<ReportRequest>(r.GetString(2),Json)!,r.GetString(3),r.GetString(4),r.GetDateTime(5),r.GetDateTime(6),r.GetInt32(7),r.GetInt32(8),r.GetString(9),r.IsDBNull(10)?null:r.GetString(10),r.IsDBNull(11)?null:r.GetString(11),r.GetInt64(12));
    public async Task<ReportJob[]> List(int owner,int offset,CancellationToken ct)
    {
        await Ensure(ct);await using var command=Source.CreateCommand($"SELECT {Columns} FROM report_job WHERE owner_id=$1 ORDER BY created_at DESC,id LIMIT 51 OFFSET $2");command.Parameters.AddWithValue(owner);command.Parameters.AddWithValue(offset);
        await using var reader=await command.ExecuteReaderAsync(ct);var jobs=new List<ReportJob>();while(await reader.ReadAsync(ct))jobs.Add(Read(reader));return jobs.ToArray();
    }
    public async Task<ReportJob> Get(Guid id,int owner,CancellationToken ct)
    {
        await Ensure(ct);await using var command=Source.CreateCommand($"SELECT {Columns} FROM report_job WHERE id=$1 AND owner_id=$2");command.Parameters.AddWithValue(id);command.Parameters.AddWithValue(owner);
        await using var reader=await command.ExecuteReaderAsync(ct);if(!await reader.ReadAsync(ct))throw new ManagementException(404,"Звіт не знайдено.");return Read(reader);
    }
    public async Task Create(Guid id,int owner,ReportRequest request,string fingerprint,CancellationToken ct)
    {
        await Ensure(ct);await using var connection=await Source.OpenConnectionAsync(ct);await using var tx=await connection.BeginTransactionAsync(ct);
        await using(var guard=new NpgsqlCommand("SELECT pg_advisory_xact_lock(732818,$1)",connection,tx)){guard.Parameters.AddWithValue(owner);await guard.ExecuteNonQueryAsync(ct);}
        await using(var existing=new NpgsqlCommand("SELECT owner_id,request::text FROM report_job WHERE id=$1",connection,tx)){
            existing.Parameters.AddWithValue(id);await using var reader=await existing.ExecuteReaderAsync(ct);
            if(await reader.ReadAsync(ct)){
                if(reader.GetInt32(0)!=owner || JsonSerializer.Serialize(JsonSerializer.Deserialize<ReportRequest>(reader.GetString(1),Json),Json)!=JsonSerializer.Serialize(request,Json))throw new ManagementException(409,"Ідентифікатор запиту вже використано.");
                return;
            }
        }
        await using(var count=new NpgsqlCommand("SELECT count(*) FROM report_job WHERE owner_id=$1 AND status IN ('queued','running')",connection,tx)){count.Parameters.AddWithValue(owner);if((long)(await count.ExecuteScalarAsync(ct))!>=5)throw new ManagementException(429,"Дочекайтеся завершення або скасуйте один із поточних звітів (максимум 5).");}
        await using var insert=new NpgsqlCommand("INSERT INTO report_job(id,owner_id,request,fingerprint,total) VALUES($1,$2,$3,$4,$5)",connection,tx);
        insert.Parameters.AddWithValue(id);insert.Parameters.AddWithValue(owner);insert.Parameters.AddWithValue(NpgsqlDbType.Jsonb,JsonSerializer.Serialize(request,Json));insert.Parameters.AddWithValue(fingerprint);insert.Parameters.AddWithValue(request.Vehicles.Length);await insert.ExecuteNonQueryAsync(ct);await tx.CommitAsync(ct);
    }
    public async Task<ReportJob?> Claim(Guid worker,CancellationToken ct)
    {
        await Ensure(ct);await using var command=Source.CreateCommand($"UPDATE report_job SET status='running',worker=$1,lease_until=now()+interval '20 seconds',updated_at=now() WHERE id=(SELECT id FROM report_job WHERE status='queued' OR (status='running' AND lease_until<now()) ORDER BY created_at FOR UPDATE SKIP LOCKED LIMIT 1) RETURNING {Columns}");command.Parameters.AddWithValue(worker);await using var reader=await command.ExecuteReaderAsync(ct);return await reader.ReadAsync(ct)?Read(reader):null;
    }
    public async Task<bool> Renew(Guid id,Guid worker,CancellationToken ct)=>await Update("lease_until=now()+interval '20 seconds'",id,worker,ct)>0;
    private async Task<int> Update(string set,Guid id,Guid worker,CancellationToken ct)
    {await using var cmd=Source.CreateCommand($"UPDATE report_job SET {set},updated_at=now() WHERE id=$1 AND worker=$2 AND status='running'");cmd.Parameters.AddWithValue(id);cmd.Parameters.AddWithValue(worker);return await cmd.ExecuteNonQueryAsync(ct);}
    public async Task Delete(Guid id,int owner,CancellationToken ct)
    {
        await Ensure(ct);
        await using var command=Source.CreateCommand("DELETE FROM report_job WHERE id=$1 AND owner_id=$2");
        command.Parameters.AddWithValue(id);command.Parameters.AddWithValue(owner);
        if(await command.ExecuteNonQueryAsync(ct)!=1)throw new ManagementException(404,"Звіт не знайдено.");
        // report_part cascades; a running worker loses its lease and cannot publish a result.
    }
    public async Task Cancel(Guid id,int owner,CancellationToken ct)
    {await Get(id,owner,ct);await using var cmd=Source.CreateCommand("UPDATE report_job SET status='cancelled',stage='cancelled',updated_at=now(),file=NULL WHERE id=$1 AND owner_id=$2 AND status IN ('queued','running')");cmd.Parameters.AddWithValue(id);cmd.Parameters.AddWithValue(owner);await cmd.ExecuteNonQueryAsync(ct);}
    public async Task<Dictionary<int,string>> Parts(Guid id,CancellationToken ct)
    {await using var cmd=Source.CreateCommand("SELECT vehicle_id,data::text FROM report_part WHERE job_id=$1");cmd.Parameters.AddWithValue(id);await using var r=await cmd.ExecuteReaderAsync(ct);var result=new Dictionary<int,string>();while(await r.ReadAsync(ct))result.Add(r.GetInt32(0),r.GetString(1));return result;}
    public async Task SavePart(Guid id,Guid worker,int vehicle,string data,CancellationToken ct)
    {
        await using var connection=await Source.OpenConnectionAsync(ct);await using var tx=await connection.BeginTransactionAsync(ct);
        await using(var guard=new NpgsqlCommand("SELECT id FROM report_job WHERE id=$1 AND worker=$2 AND status='running' FOR UPDATE",connection,tx)){guard.Parameters.AddWithValue(id);guard.Parameters.AddWithValue(worker);if(await guard.ExecuteScalarAsync(ct)==null)throw new OperationCanceledException();}
        await using(var cmd=new NpgsqlCommand("INSERT INTO report_part(job_id,vehicle_id,data) VALUES($1,$2,$3) ON CONFLICT(job_id,vehicle_id) DO UPDATE SET data=excluded.data",connection,tx)){cmd.Parameters.AddWithValue(id);cmd.Parameters.AddWithValue(vehicle);cmd.Parameters.AddWithValue(NpgsqlDbType.Jsonb,data);await cmd.ExecuteNonQueryAsync(ct);}
        await using(var cmd=new NpgsqlCommand("UPDATE report_job SET completed=(SELECT count(*) FROM report_part WHERE job_id=$1),stage='calculating',updated_at=now() WHERE id=$1",connection,tx)){cmd.Parameters.AddWithValue(id);await cmd.ExecuteNonQueryAsync(ct);}await tx.CommitAsync(ct);
    }
    public Task<int> Assembling(Guid id,Guid worker,CancellationToken ct)=>Update("stage='excel'",id,worker,ct);
    public Task<int> Release(Guid id,Guid worker,CancellationToken ct)=>Update("status='queued',worker=NULL,lease_until=NULL",id,worker,ct);
    public async Task Finish(Guid id,Guid worker,byte[] file,string name,CancellationToken ct)
    {await using var cmd=Source.CreateCommand("UPDATE report_job SET status='ready',stage='ready',file=$3,file_name=$4,updated_at=now(),lease_until=NULL WHERE id=$1 AND worker=$2 AND status='running'");cmd.Parameters.AddWithValue(id);cmd.Parameters.AddWithValue(worker);cmd.Parameters.AddWithValue(file);cmd.Parameters.AddWithValue(name);if(await cmd.ExecuteNonQueryAsync(ct)!=1)throw new OperationCanceledException();}
    public async Task Fail(Guid id,Guid worker,string error,CancellationToken ct)
    {await using var cmd=Source.CreateCommand("UPDATE report_job SET status='failed',stage='failed',error=$3,updated_at=now(),lease_until=NULL WHERE id=$1 AND worker=$2 AND status='running'");cmd.Parameters.AddWithValue(id);cmd.Parameters.AddWithValue(worker);cmd.Parameters.AddWithValue(error);await cmd.ExecuteNonQueryAsync(ct);}
    public async Task<byte[]> Download(Guid id,int owner,CancellationToken ct)
    {await using var cmd=Source.CreateCommand("SELECT file FROM report_job WHERE id=$1 AND owner_id=$2 AND status='ready'");cmd.Parameters.AddWithValue(id);cmd.Parameters.AddWithValue(owner);return await cmd.ExecuteScalarAsync(ct) as byte[] ?? throw new ManagementException(409,"Звіт ще не готовий.");}
    private const string Schema="""
CREATE TABLE IF NOT EXISTS report_job (
 id uuid PRIMARY KEY, owner_id integer NOT NULL, request jsonb NOT NULL, fingerprint text NOT NULL,
 status text NOT NULL DEFAULT 'queued' CHECK (status IN ('queued','running','ready','cancelled','failed')),
 created_at timestamptz NOT NULL DEFAULT now(), updated_at timestamptz NOT NULL DEFAULT now(),
 completed integer NOT NULL DEFAULT 0, total integer NOT NULL, stage text NOT NULL DEFAULT 'queued',
 error text, worker uuid, lease_until timestamptz, file bytea, file_name text,
 CHECK (status <> 'ready' OR file IS NOT NULL)
);
CREATE INDEX IF NOT EXISTS report_job_owner_created ON report_job(owner_id,created_at DESC);
CREATE INDEX IF NOT EXISTS report_job_pending ON report_job(created_at) WHERE status IN ('queued','running');
CREATE TABLE IF NOT EXISTS report_part (
 job_id uuid NOT NULL REFERENCES report_job(id) ON DELETE CASCADE,
 vehicle_id integer NOT NULL, data jsonb NOT NULL, PRIMARY KEY(job_id,vehicle_id)
);
""";
}
