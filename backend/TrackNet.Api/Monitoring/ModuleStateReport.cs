using System.Globalization;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using NetTopologySuite.Geometries.Prepared;
using TrackNet.Api.Geozones;
using TrackNet.Api.Users;
using TrackNet.Api.Vehicles;
using TrackNet.Data;

namespace TrackNet.Api.Monitoring;

public sealed record CurrentModule(int VehicleId,int? Id,string? SerialNo,string? Imei);
public sealed record ModuleStateRow(ReportVehicle Vehicle,CurrentModule Module,DateTime? LastTime,long? AgeSeconds,string Status,int? Speed,int? Satellites,decimal? Latitude,decimal? Longitude,int? Battery,int? Onboard,string[] Zones,string? Address=null,string? ActivityAddress=null,decimal? AddressLatitude=null,decimal? AddressLongitude=null);
public sealed record ModuleStateData(DateTime At,ModuleStateRow[] Rows,int[] SkippedZoneIds);
public sealed class ModuleStateReport(TrackNetDbContext db,VehicleReader visibility,GeozoneReport access,PositionReader positions,TrackNet.Api.SavedRoutes.NominatimClient? geocoder=null)
{
    public const string Note="Останнє GPS-повідомлення не пізніше обраного часу. Застаріле: рух > 5 км/год — понад 15 хв; стоянка — понад 10 год. Це оцінка давності, а не перевірка зв’язку. Призначення модулів і межі зон — поточні.";
    public static DateTime ParseTime(string value)
    {
        if (!DateTime.TryParseExact(value,["yyyy-MM-ddTHH:mm","yyyy-MM-ddTHH:mm:ss"],CultureInfo.InvariantCulture,DateTimeStyles.None,out var at)) throw new ManagementException(400,"Оберіть коректну дату і час без часового поясу.");
        return DateTime.SpecifyKind(at,DateTimeKind.Unspecified);
    }
    private Task<CurrentModule[]> Modules(int actor,int[] ids,CancellationToken ct)=>visibility.VisibleVehicles(actor).Where(v=>ids.Contains(v.Id)).OrderBy(v=>v.Id)
        .Select(v=>new CurrentModule(v.Id,v.ModuleId,v.Module==null?null:v.Module.SerialNo,v.Module==null?null:v.Module.Imei)).ToArrayAsync(ct);
    public async Task<ModuleStateData> Read(int actor,string time,int[] ids,CancellationToken ct)
    {
        var at=ParseTime(time); var vehicles=await access.Vehicles(actor,ids).ToArrayAsync(ct);
        if(vehicles.Length!=ids.Length) throw new ManagementException(404,"Транспорт не знайдено або він недоступний.");
        var modules=await Modules(actor,ids,ct);
        var zoneQuery=db.Geozones.AsNoTracking().OrderBy(z=>z.Id).Select(z=>new HistoryZone(z.Id,z.Name,z.Shapes));
        var zones=await zoneQuery.Take(201).ToArrayAsync(ct);
        if(zones.Length>200) throw new ManagementException(422,"У звіті підтримується до 200 геозон.");
        var geometry=new LegacyReportZones(zones);var addresses=new LegacyReportAddresses(geocoder,geometry);
        var currentPositions=await visibility.VisibleVehicles(actor).Where(v=>ids.Contains(v.Id)).Select(v=>new {v.Id,v.Latitude,v.Longitude}).ToArrayAsync(ct);
        var now=TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow,TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv"));
        var rows=new List<ModuleStateRow>();
        foreach(var vehicle in vehicles){
            var last=await positions.ReadLastAsync(vehicle.Id,at,ct);
            if(last.Point==null)continue;
            if(last.Ambiguous)throw new ManagementException(422,"Кілька GPS-позицій мають однаковий час. Неможливо однозначно визначити останню позицію.");
            var current=currentPositions.Single(v=>v.Id==vehicle.Id);var point=last.Point;
            var activity=point.Latitude is not null and not 0&&point.Longitude is not null and not 0?await addresses.Resolve(point.Latitude,point.Longitude,ct):"";
            var row=Describe(vehicle,modules.Single(m=>m.VehicleId==vehicle.Id),last,now) with {
                Address=await addresses.Resolve(current.Latitude,current.Longitude,ct),ActivityAddress=activity,
                AddressLatitude=current.Latitude,AddressLongitude=current.Longitude,
                Zones=zones.Where(z=>geometry.Contains(z.Id,point.Latitude,point.Longitude)).Select(z=>z.Name).ToArray()
            };
            rows.Add(row);
        }
        var currentZones=await zoneQuery.Take(201).ToArrayAsync(ct);
        if(!zones.SequenceEqual(currentZones)) throw new ManagementException(409,"Геозони змінилися. Сформуйте звіт повторно.");
        await access.VerifyVehicles(actor,vehicles,ct);
        var result=new ModuleStateData(at,rows.ToArray(),[]); await Verify(actor,result,ct); return result;
    }
    public async Task Verify(int actor,ModuleStateData data,CancellationToken ct) {
        await access.VerifyVehicles(actor,data.Rows.Select(r=>r.Vehicle).ToArray(),ct);
        var current=await Modules(actor,data.Rows.Select(r=>r.Vehicle.Id).ToArray(),ct);
        if(!current.SequenceEqual(data.Rows.Select(r=>r.Module))) throw new ManagementException(409,"Призначення модулів змінилося. Сформуйте звіт повторно.");
    }
    public static ModuleStateRow Describe(ReportVehicle vehicle,CurrentModule module,LastTelemetry last,DateTime at)
    {
        var p=last.Point; var age=p==null?(long?)null:(long)(at-p.Time).TotalSeconds;
        var valid=p!=null && !last.Ambiguous && p.Latitude is >=-90 and <=90 && p.Longitude is >=-180 and <=180;
        var status=p?.Speed==null?"Нет данных":age/60>(p.Speed>5?15:600)?"нет связи":p.Speed>5?$"{p.Speed} км/ч":"стоит";
        return new(vehicle,module,p?.Time,age,status,last.Ambiguous?null:p?.Speed,last.Ambiguous?null:p?.Satellites,valid?p!.Latitude:null,valid?p!.Longitude:null,
            last.Ambiguous?null:p?.Battery,last.Ambiguous?null:p?.Onboard,[]);
    }
    public static byte[] Excel(ModuleStateData data,CancellationToken ct=default)
    {
        return LegacyReportExports.Modules(data,ct);
    }
    private static void Number(IXLCell cell,int? value) { if(value.HasValue) cell.Value=value.Value; else cell.Value="Немає даних"; }
}
