using System.Globalization;
using TrackNet.Gps;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args.Length is < 1 or > 2) throw new ArgumentException("GpsReplay yyyy-MM-dd [reference.csv] < positions.csv");
var start = DateTime.ParseExact(args[0], "yyyy-MM-dd", CultureInfo.InvariantCulture);
var end = start.AddDays(1);
var reference = args.Length == 2 ? File.ReadLines(args[1]).Skip(1).Select(line =>
{
    var fields = line.Split(',');
    return (int.Parse(fields[0]), DateTime.Parse(fields[1]));
}).ToHashSet() : [];
var stats = new SortedDictionary<int, Vehicle>();
while (Console.ReadLine() is { } line)
{
    var f = line.Split(',');
    if (f.Length != 6) throw new InvalidDataException("Expected mobile_id,time,latitude,longitude,speed,distance");
    var id = int.Parse(f[0]);
    var time = DateTime.Parse(f[1]);
    if (time >= end) throw new InvalidDataException("Unexpected time past replay day");
    if (!stats.TryGetValue(id, out var v)) stats[id] = v = new Vehicle();
    if (time >= start) v.Total++;
    if (f[2] == "" || f[3] == "" || f[4] == "" ||
        decimal.Parse(f[2]) is < -90 or > 90 || decimal.Parse(f[3]) is < -180 or > 180 || int.Parse(f[4]) < 0)
    {
        if (time >= start) v.Skipped++;
        continue;
    }
    var point = new TrackFix(time, decimal.Parse(f[2]), decimal.Parse(f[3]), int.Parse(f[4]));
    var decision = v.Filter.Evaluate(point);
    if (time < start) continue;
    var meters = f[5] == "" ? 0 : Math.Max(0, int.Parse(f[5]));
    var match = reference.Contains((id, time));
    if (match) v.Matched++;
    switch (decision)
    {
        case FixDecision.Jump: v.Triggers++; break;
        case FixDecision.Impossible: v.Impossible++; break;
        case FixDecision.Recovering: v.Waiting++; break;
        case FixDecision.Resume: v.Resumed++; v.ResetMeters += meters; continue;
        case FixDecision.Unordered: v.Skipped++; continue;
        default: continue;
    }
    if (match) v.ReferenceRejected++;
    v.RejectedMeters += meters;
}
Console.WriteLine("mobile_id,total,skipped,rejected,triggers,impossible,recovering,resumed,active_end,rejected_m,reset_m,reference,reference_rejected");
foreach (var (id,v) in stats.Where(pair => pair.Value.Total > 0))
    Console.WriteLine($"{id},{v.Total},{v.Skipped},{v.Triggers+v.Impossible+v.Waiting},{v.Triggers},{v.Impossible},{v.Waiting},{v.Resumed},{(v.Filter.Active?1:0)},{v.RejectedMeters},{v.ResetMeters},{v.Matched},{v.ReferenceRejected}");

sealed class Vehicle
{
    public readonly GpsAntiSpoof Filter = new();
    public int Total, Skipped, Triggers, Impossible, Waiting, Resumed, Matched, ReferenceRejected;
    public long RejectedMeters, ResetMeters;
}
