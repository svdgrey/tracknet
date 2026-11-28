using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TrackNet.Api.Users;
using TrackNet.Api.Vehicles;
using TrackNet.Data;

namespace TrackNet.Api.Monitoring;

public sealed record FuelPoint(decimal Raw, decimal Litres);
public sealed record FuelCurve(int Id, string Name, string Encoding, FuelPoint[] Points);
public sealed record FuelCalibrationCard(string Version, int? ModuleId, FuelCurve[] Curves);
public sealed record FuelCalibrationUpdate(string Version, FuelCurve[] Curves);

public sealed class FuelCalibration(TrackNetDbContext db, VehicleReader visibility)
{
    public static (int Bytes, decimal Max) Format(string encoding) => encoding switch
    {
        "uint8" => (1, 255), "uint16" => (2, 65535), "int16" => (2, 32767), "uint32" => (4, uint.MaxValue),
        _ => throw new ManagementException(400, "Оберіть формат сирого значення датчика.")
    };
    public static void Validate(FuelCurve[] curves)
    {
        if (curves == null || curves.Length > 16) throw new ManagementException(400, "Дозволено до 16 датчиків.");
        var ids = new HashSet<int>();
        foreach (var c in curves)
        {
            if (c == null || c.Id is < 1 or > 65535 || !ids.Add(c.Id) || string.IsNullOrWhiteSpace(c.Name) || c.Name.Length > 100 || c.Points == null || c.Points.Length is < 2 or > 200)
                throw new ManagementException(400, "Вкажіть унікальний AVL ID, назву і від 2 до 200 точок.");
            var (_, max) = Format(c.Encoding);
            if (c.Points.Any(p => p == null || p.Raw < 0 || p.Raw > max || p.Raw != decimal.Truncate(p.Raw) || p.Litres is < 0 or > 100000 || decimal.Round(p.Litres, 3) != p.Litres))
                throw new ManagementException(400, "Сирі значення — цілі числа в межах формату; літри — 0–100000, до 3 десяткових знаків.");
            var direction = Math.Sign(c.Points[1].Litres - c.Points[0].Litres);
            if (direction == 0 || c.Points.Zip(c.Points.Skip(1)).Any(p => p.First.Raw >= p.Second.Raw || Math.Sign(p.Second.Litres - p.First.Litres) != direction))
                throw new ManagementException(400, "Сирі значення повинні зростати; літри — послідовно зростати або спадати без повторів.");
        }
    }
    public static SensorValue Convert(FuelCurve c, SensorValue sensor)
    {
        var (bytes, _) = Format(c.Encoding);
        if (sensor.Raw.Length != bytes * 2 || !uint.TryParse(sensor.Raw, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var unsigned))
            return sensor with { Name = c.Name, Value = null, Unit = "л", Display = "Невідповідний формат датчика", Status = "invalid" };
        decimal raw = c.Encoding == "int16" ? unchecked((short)unsigned) : unsigned;
        if (raw < c.Points[0].Raw || raw > c.Points[^1].Raw)
            return sensor with { Name = c.Name, Value = null, Unit = "л", Display = "Поза межами калібрування", Status = "out-of-range" };
        var right = Array.FindIndex(c.Points, p => p.Raw >= raw);
        var b = c.Points[right]; var a = c.Points[Math.Max(0, right - 1)];
        var litres = a.Raw == b.Raw ? b.Litres : a.Litres + (raw - a.Raw) * (b.Litres - a.Litres) / (b.Raw - a.Raw);
        litres = decimal.Round(litres, 3, MidpointRounding.AwayFromZero);
        return sensor with { Name = c.Name, Value = litres, Unit = "л", Display = litres.ToString("0.###", CultureInfo.GetCultureInfo("uk-UA")), Status = "ok" };
    }
    private async Task<int?> Module(int actor, int vehicle, CancellationToken ct)
    {
        var row = await visibility.VisibleVehicles(actor).Where(v => v.Id == vehicle).Select(v => new { v.ModuleId }).SingleOrDefaultAsync(ct);
        return row == null ? throw new ManagementException(404, "Транспорт не знайдено або він недоступний.") : row.ModuleId;
    }
    private Task<bool> Ready(CancellationToken ct) => db.Database.SqlQuery<bool>($"SELECT to_regclass('public.tracknet_fuel_calibration') IS NOT NULL AS \"Value\"").SingleAsync(ct);
    public async Task<FuelCalibrationCard> Read(int actor, int vehicle, CancellationToken ct)
    {
        var module = await Module(actor, vehicle, ct);
        if (!await Ready(ct)) throw new ManagementException(503, "Сховище калібрування ще не підготовлено.");
        var rows = await db.Database.SqlQuery<Row>($"SELECT module_id AS \"ModuleId\", version::text AS \"Version\", curves::text AS \"Curves\" FROM public.tracknet_fuel_calibration WHERE mobile_id={vehicle}").ToArrayAsync(ct);
        var row = rows.SingleOrDefault();
        if (module != await Module(actor, vehicle, ct)) throw new ManagementException(409, "Призначення модуля змінилося. Оновіть форму.");
        return new($"{module}:{row?.Version ?? "none"}", module, row != null && row.ModuleId == module ? JsonSerializer.Deserialize<FuelCurve[]>(row.Curves)! : []);
    }
    public async Task<FuelCalibrationCard> Save(int actor, int vehicle, FuelCalibrationUpdate input, CancellationToken ct)
    {
        Validate(input.Curves);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT id FROM public.vehicle WHERE id={vehicle} FOR UPDATE", ct);
        var current = await Read(actor, vehicle, ct);
        if (input.Version != current.Version) throw new ManagementException(409, "Калібрування змінилося. Оновіть форму перед збереженням.");
        if (current.ModuleId == null && input.Curves.Length > 0) throw new ManagementException(400, "Спочатку призначте GPS-модуль транспорту.");
        var json = JsonSerializer.Serialize(input.Curves); var version = Guid.NewGuid();
        await db.Database.ExecuteSqlAsync($"INSERT INTO public.tracknet_fuel_calibration(mobile_id,module_id,version,curves) VALUES ({vehicle},{current.ModuleId},{version},CAST({json} AS jsonb)) ON CONFLICT(mobile_id) DO UPDATE SET module_id=EXCLUDED.module_id,version=EXCLUDED.version,curves=EXCLUDED.curves", ct);
        await tx.CommitAsync(ct);
        return new($"{current.ModuleId}:{version}", current.ModuleId, input.Curves);
    }
    public async Task<SensorValue[]> Apply(int actor, int vehicle, SensorValue[] sensors, CancellationToken ct)
    {
        if (!await Ready(ct)) return sensors;
        var card = await Read(actor, vehicle, ct);
        return sensors.Select(s => card.Curves.FirstOrDefault(c => c.Id == s.Id) is { } curve ? Convert(curve, s) : s).ToArray();
    }
    private sealed class Row { public int? ModuleId { get; set; } public string Version { get; set; } = ""; public string Curves { get; set; } = "[]"; }
}
