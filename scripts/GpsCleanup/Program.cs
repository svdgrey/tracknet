using System.Data;
using Npgsql;
using TrackNet.Gps;

// See docs/gps-quality.md. Run close to the database, with GPS writers stopped for apply.
if (args is not [_, "--preview"] && args is not [_, "--apply", _, _, _])
{
    Console.Error.WriteLine("Usage: GpsCleanup database --preview | database --apply deleteCount normalizeCount cacheCount");
    return 2;
}
var apply = args[1] == "--apply";
var settings = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("TRACKNET_CLEANUP_CONNECTION")
    ?? throw new InvalidOperationException("Set TRACKNET_CLEANUP_CONNECTION."));
if (settings.Database != args[0]) throw new InvalidOperationException("Unexpected target database.");
var zone = Environment.GetEnvironmentVariable("GPS_LEGACY_TIME_ZONE") ?? "Europe/Kyiv";
var options = new GpsQualityOptions
{
    UkraineOnly = true,
    MaxFutureSeconds = int.Parse(Environment.GetEnvironmentVariable("GPS_MAX_FUTURE_SECONDS") ?? "60"),
    MaxSpeedKmh = Environment.GetEnvironmentVariable("GPS_MAX_SPEED_KMH") is { } max ? int.Parse(max) : null
};
var policy = new GpsQualityPolicy(options);
using var db = new NpgsqlConnection(settings.ConnectionString);
db.Open();
using var tx = db.BeginTransaction(IsolationLevel.RepeatableRead);
NpgsqlCommand Command(string sql) => new(sql, db, tx) { CommandTimeout = 0 };
int Run(string sql)
{
    using var c = Command(sql);
    return c.ExecuteNonQuery();
}
Run("SET LOCAL lock_timeout = '5s'; SET LOCAL search_path = pg_catalog, pg_temp");
if (!apply) Run("SET TRANSACTION READ ONLY");
else Run("LOCK TABLE public.vehicle, public.position IN SHARE ROW EXCLUSIVE MODE");
using var target = Command("SELECT current_database(), transaction_timestamp()");
DateTimeOffset now;
using (var r = target.ExecuteReader())
{
    r.Read();
    if (r.GetString(0) != args[0]) throw new InvalidOperationException("Wrong database.");
    now = r.GetFieldValue<DateTimeOffset>(1);
}
Console.WriteLine($"{settings.Host}/{args[0]}  {zone}  {now:O}");
var cache = new HashSet<int>();
var lastTimes = new Dictionary<int, DateTimeOffset>();
using (var vehicles = Command("""
    SELECT id, CASE WHEN latitude BETWEEN -90 AND 90 THEN latitude END,
           CASE WHEN longitude BETWEEN -180 AND 180 THEN longitude END,
           latest_pos_time AT TIME ZONE @zone, direction
    FROM public.vehicle
    WHERE latitude IS NOT NULL OR longitude IS NOT NULL OR latest_pos_time IS NOT NULL
    """))
{
    vehicles.Parameters.AddWithValue("zone", zone);
    using var rows = vehicles.ExecuteReader();
    while (rows.Read())
    {
        int id = rows.GetInt32(0);
        if (!rows.IsDBNull(3)) lastTimes[id] = rows.GetFieldValue<DateTimeOffset>(3);
        if (rows.IsDBNull(1) || rows.IsDBNull(2)
            || policy.CoordinateError(rows.GetDecimal(1), rows.GetDecimal(2)) != null
            || (!rows.IsDBNull(4) && rows.GetInt32(4) is < 0 or > 360)
            || (lastTimes.TryGetValue(id, out var time) && time > now.AddSeconds(options.MaxFutureSeconds)))
            cache.Add(id);
    }
}
if (apply) Run("CREATE TEMP TABLE fixes(rel oid, loc tid, reason text, course integer) ON COMMIT DROP");
// The inherited parent covers all months. A ctid is unique only within its physical table.
using (var scan = Command("""
    DECLARE positions NO SCROLL CURSOR FOR
    SELECT tableoid, ctid::text, time AT TIME ZONE @zone,
           CASE WHEN latitude BETWEEN -90 AND 90 THEN latitude END,
           CASE WHEN longitude BETWEEN -180 AND 180 THEN longitude END,
           direction, sattelits, speed, distance, mobile_id
    FROM public.position
    """))
{
    scan.Parameters.AddWithValue("zone", zone);
    scan.ExecuteNonQuery();
}
var totals = new Dictionary<string, long>();
long scanned = 0, remove = 0, normalize = 0;
using var fetch = Command("FETCH FORWARD 16384 FROM positions");
while (true)
{
    var changes = new List<(uint Rel, string Loc, string Reason, int? Course)>();
    using (var rows = fetch.ExecuteReader())
    {
        if (!rows.HasRows) break;
        while (rows.Read())
        {
            scanned++;
            string reason;
            int? course = null;
            if (rows.IsDBNull(3) || rows.IsDBNull(4)) reason = "missing-or-invalid-coordinates";
            else if (rows.IsDBNull(2) || rows.IsDBNull(5) || rows.IsDBNull(6) || rows.IsDBNull(8))
                reason = "missing-navigation";
            else
            {
                var p = new GpsRecord(rows.GetFieldValue<DateTimeOffset>(2), rows.GetDecimal(3), rows.GetDecimal(4),
                    rows.GetInt32(5), rows.GetInt32(6), rows.IsDBNull(7) ? null : rows.GetInt32(7), rows.GetInt32(8));
                var result = policy.Evaluate(p, now);
                if (result.Quality is { } q) reason = string.Join(",", q.Reasons);
                else if (result.Direction != p.Direction)
                {
                    reason = "normalize-direction";
                    course = result.Direction;
                }
                else continue;
            }
            totals[reason] = totals.GetValueOrDefault(reason) + 1;
            int id = rows.GetInt32(9);
            if (lastTimes.TryGetValue(id, out var last) && !rows.IsDBNull(2)
                && rows.GetFieldValue<DateTimeOffset>(2) == last) cache.Add(id);
            if (course.HasValue) normalize++; else remove++;
            if (apply) changes.Add((rows.GetFieldValue<uint>(0), rows.GetString(1), reason, course));
        }
    }
    if (changes.Count == 0) continue;
    using var copy = db.BeginTextImport("COPY pg_temp.fixes FROM STDIN");
    foreach (var f in changes)
        copy.WriteLine($"{f.Rel}\t{f.Loc}\t{f.Reason}\t{f.Course?.ToString() ?? @"\N"}");
}
Run("CLOSE positions");
foreach (var item in totals.OrderByDescending(p => p.Value)) Console.WriteLine($"{item.Key} {item.Value}");
Console.WriteLine($"Scanned {scanned}, delete {remove}, normalize {normalize}, refresh {cache.Count}");
if (!apply) return 0;
if (remove != long.Parse(args[2]) || normalize != long.Parse(args[3]) || cache.Count != int.Parse(args[4]))
    throw new InvalidOperationException("Counts changed. Run preview again.");
if (remove + normalize + cache.Count == 0) return 0;
Run("""
    ANALYZE pg_temp.fixes;
    CREATE TABLE IF NOT EXISTS public.tracknet_gps_cleanup_archive (
        run_at timestamptz NOT NULL, source_table text NOT NULL, reason text NOT NULL, original jsonb NOT NULL
    );
    """);
var archived = Run("""
    INSERT INTO public.tracknet_gps_cleanup_archive
    SELECT transaction_timestamp(), p.tableoid::regclass::text, f.reason, to_jsonb(p)
    FROM public.position p JOIN pg_temp.fixes f ON (p.tableoid,p.ctid)=(f.rel,f.loc)
    """);
if (archived != remove + normalize) throw new InvalidOperationException("Archive count mismatch.");
var deleted = Run("""
    DELETE FROM public.position p USING pg_temp.fixes f
    WHERE (p.tableoid,p.ctid)=(f.rel,f.loc) AND f.course IS NULL
    """);
var corrected = Run("""
    UPDATE public.position p SET direction=f.course FROM pg_temp.fixes f
    WHERE (p.tableoid,p.ctid)=(f.rel,f.loc) AND f.course IS NOT NULL
    """);
if (deleted != remove || corrected != normalize) throw new InvalidOperationException("Write count mismatch.");
if (cache.Count > 0)
{
    using var refresh = Command("""
        WITH backup AS (
            INSERT INTO public.tracknet_gps_cleanup_archive
            SELECT transaction_timestamp(), 'public.vehicle', 'refresh-cache',
                   jsonb_build_object('id',id,'latitude',latitude,'longitude',longitude,
                                      'speed',speed,'direction',direction,'latest_pos_time',latest_pos_time)
            FROM public.vehicle WHERE id = ANY(@ids)
            RETURNING (original->>'id')::int AS id
        )
        UPDATE public.vehicle v SET (latitude,longitude,speed,direction,latest_pos_time) = (
            SELECT latitude,longitude,NULL::integer,direction,time FROM public.position
            WHERE mobile_id=v.id ORDER BY time DESC LIMIT 1
        ) FROM backup WHERE v.id=backup.id
        """);
    refresh.Parameters.AddWithValue("ids", cache.ToArray());
    if (refresh.ExecuteNonQuery() != cache.Count) throw new InvalidOperationException("Cache count mismatch.");
}
tx.Commit();
Console.WriteLine($"Committed. Archived {archived + cache.Count} rows in public.tracknet_gps_cleanup_archive.");
return 0;
