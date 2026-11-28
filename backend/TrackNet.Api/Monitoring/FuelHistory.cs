using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using TrackNet.Api.Users;
using TrackNet.Data;

namespace TrackNet.Api.Monitoring;

public sealed record FuelHistoryPoint(DateTime Time, decimal? Litres, string Status);
public sealed record FuelSensorOption(int Id, string Name);
public sealed record FuelHistoryResult(int SensorId, string Name, DateTime From, DateTime Until, FuelSensorOption[] Sensors, FuelHistoryPoint[] Points, FuelEvent[] Events, decimal MinimumChangeLitres);

public sealed class FuelHistory(TrackNetDbContext db, FuelCalibration calibration)
{
    public const int MaxPoints = 20000;
    public async Task<FuelHistoryResult> Read(int actor, int vehicle, int? sensor, string from, string to, CancellationToken ct, decimal minimumChangeLitres = 20)
    {
        FuelEvents.Validate(minimumChangeLitres);
        var range = HistoryReader.Range(from, to);
        var card = await calibration.Read(actor, vehicle, ct); // Includes visibility checks, before accessing IO.
        var curve = sensor.HasValue ? card.Curves.SingleOrDefault(c => c.Id == sensor.Value) : card.Curves.FirstOrDefault();
        if (curve == null) throw new ManagementException(422, "Для цього датчика немає калібрування. Спочатку налаштуйте тарування пального.");
        if (!await db.Database.SqlQuery<bool>($"SELECT to_regclass('public.tracknet_gps_io') IS NOT NULL AS \"Value\"").SingleAsync(ct))
            throw new ManagementException(503, "Сховище датчиків ще не підготовлено.");
        // Keep rows where this sensor is absent: they break the chart instead of carrying old values forward.
        var rows = await db.Database.SqlQueryRaw<Row>("""
            SELECT time AS "Time", (SELECT v->>'Hex' FROM jsonb_array_elements(payload->'Values') v
                WHERE v->>'Id'=@sensor LIMIT 1) AS "Hex"
            FROM public.tracknet_gps_io
            WHERE mobile_id=@vehicle AND source='teltonika' AND time>=@from AND time<@until
            ORDER BY time LIMIT 20001
            """, new NpgsqlParameter("sensor", curve.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)), new NpgsqlParameter("vehicle", vehicle),
            new NpgsqlParameter("from", NpgsqlDbType.Timestamp) { Value = range.From }, new NpgsqlParameter("until", NpgsqlDbType.Timestamp) { Value = range.Until }).ToArrayAsync(ct);
        var current = await calibration.Read(actor, vehicle, ct);
        if (current.Version != card.Version) throw new ManagementException(409, "Калібрування або модуль змінилися. Побудуйте графік повторно.");
        if (rows.Length > MaxPoints) throw new ManagementException(422, "Понад 20 000 вимірювань. Скоротіть період; неповний графік не відображається.");
        var points = rows.Select(r => Point(curve, r.Time, r.Hex)).ToArray();
        return new(curve.Id, curve.Name, range.From, range.Until, card.Curves.Select(c => new FuelSensorOption(c.Id,c.Name)).ToArray(),
            points, FuelEvents.Detect(points, minimumChangeLitres), minimumChangeLitres);
    }
    public static FuelHistoryPoint Point(FuelCurve curve, DateTime time, string? hex)
    {
        if (hex == null) return new(time, null, "missing");
        var value = FuelCalibration.Convert(curve, new(curve.Id,curve.Name,null,"","","unknown",hex));
        return new(time, value.Value, value.Status);
    }
    private sealed class Row { public DateTime Time { get; set; } public string? Hex { get; set; } }
}
