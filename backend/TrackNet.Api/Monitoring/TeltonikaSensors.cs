using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TrackNet.Api.Users;
using TrackNet.Api.Vehicles;
using TrackNet.Data;

namespace TrackNet.Api.Monitoring;

public sealed record SensorValue(int Id, string Name, decimal? Value, string Unit, string Display, string Status, string Raw);
public sealed record SensorSnapshot(DateTime? Time, string Profile, SensorValue[] Sensors);

public static class TeltonikaSensors
{
    // Teltonika FMB AVL definitions, not CAN/LLS tank calibration.
    // https://wiki.teltonika-gps.com/view/FMB204_Teltonika_Data_Sending_Parameters_ID
    public static SensorValue Decode(int id, string hex)
    {
        var spec = id switch
        {
            1 => ("Цифровий вхід 1", 1, 1m, "", 1m),
            239 => ("Запалювання", 1, 1m, "", 1m),
            240 => ("Рух", 1, 1m, "", 1m),
            66 => ("Зовнішнє живлення", 2, .001m, "В", 65535m),
            67 => ("Напруга акумулятора", 2, .001m, "В", 65535m),
            68 => ("Струм акумулятора", 2, .001m, "А", 65535m),
            16 => ("Одометр", 4, .001m, "км", 2147483647m),
            89 => ("Рівень пального CAN", 1, 1m, "%", 100m),
            202 => ("Температура LLS 1", 1, 1m, "°C", 127m),
            _ => ($"IO {id}", 0, 1m, "", 0m)
        };
        var (name, bytes, scale, unit, max) = spec;
        var raw = hex.Length > 128 ? hex[..128] + "…" : hex;
        if (bytes == 0) return new(id, name, null, "", "Немає профілю", "unknown", raw);
        if (hex.Length != bytes * 2 || !uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var number))
            return new(id, name, null, unit, "Некоректний формат", "invalid", raw);
        decimal value = id == 202 ? unchecked((sbyte)number) : number;
        if (value > max) return new(id, name, null, unit, "Некоректне значення", "invalid", raw);
        value *= scale;
        var display = id is 1 or 239 or 240 ? (value == 1 ? "Увімкнено" : "Вимкнено") : value.ToString("0.###", CultureInfo.GetCultureInfo("uk-UA"));
        return new(id, name, value, unit, display, "ok", raw);
    }
    public static SensorValue[] Parse(string payload)
    {
        using var json = JsonDocument.Parse(payload);
        return json.RootElement.GetProperty("Values").EnumerateArray()
            .Select(v => Decode(v.GetProperty("Id").GetInt32(), v.GetProperty("Hex").GetString()!)).OrderBy(v => v.Id).ToArray();
    }
}

public sealed class SensorReader(TrackNetDbContext db, VehicleReader visibility)
{
    public async Task<SensorSnapshot> Read(int actor, int vehicle, CancellationToken ct)
    {
        await Verify(actor, vehicle, ct);
        // Missing optional table is an explicit unavailable state, never an empty successful reading.
        var ready = await db.Database.SqlQuery<bool>($"SELECT to_regclass('public.tracknet_gps_io') IS NOT NULL AS \"Value\"").SingleAsync(ct);
        if (!ready) throw new ManagementException(503, "Сховище датчиків ще не підготовлено.");
        var rows = await db.Database.SqlQuery<SensorRow>($"SELECT time AS \"Time\", payload::text AS \"Payload\" FROM public.tracknet_gps_io WHERE mobile_id={vehicle} AND source='teltonika' ORDER BY time DESC LIMIT 1").ToArrayAsync(ct);
        await Verify(actor, vehicle, ct);
        var sensors = rows.Length == 0 ? [] : await new FuelCalibration(db, visibility).Apply(actor, vehicle, TeltonikaSensors.Parse(rows[0].Payload), ct);
        await Verify(actor, vehicle, ct);
        return new(rows.Length == 0 ? null : rows[0].Time, "Teltonika FMB · базові параметри / калібрування", sensors);
    }
    private async Task Verify(int actor, int vehicle, CancellationToken ct)
    {
        if (!await visibility.VisibleVehicles(actor).AnyAsync(v => v.Id == vehicle, ct)) throw new ManagementException(404, "Транспорт не знайдено або він недоступний.");
    }
    private sealed class SensorRow { public DateTime Time { get; set; } public string Payload { get; set; } = ""; }
}
