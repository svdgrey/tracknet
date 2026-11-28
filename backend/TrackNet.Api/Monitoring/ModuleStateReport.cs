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
public sealed record ModuleStateRow(ReportVehicle Vehicle,CurrentModule Module,DateTime? LastTime,long? AgeSeconds,string Status,int? Speed,int? Satellites,decimal? Latitude,decimal? Longitude,int? Battery,int? Onboard,string[] Zones);
public sealed record ModuleStateData(DateTime At,ModuleStateRow[] Rows,int[] SkippedZoneIds);
public sealed class ModuleStateReport(TrackNetDbContext db,VehicleReader visibility,GeozoneReport access,PositionReader positions)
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
        var areas=new List<(HistoryZone Zone,IPreparedGeometry[] Areas)>(); var skipped=new List<int>();
        foreach(var zone in zones) {
            try { var shapes=GeozoneGeometry.Parse(zone.Shapes); if(shapes.Length==0) skipped.Add(zone.Id); else areas.Add((zone,shapes.Select(PreparedGeometryFactory.Prepare).ToArray())); }
            catch(ManagementException) { skipped.Add(zone.Id); }
        }
        var rows=new List<ModuleStateRow>();
        foreach(var vehicle in vehicles) {
            var last=await positions.ReadLastAsync(vehicle.Id,at,ct);
            var row=Describe(vehicle,modules.Single(m=>m.VehicleId==vehicle.Id),last,at);
            if(row.Latitude.HasValue && row.Longitude.HasValue) {
                var point=new Point((double)row.Longitude.Value,(double)row.Latitude.Value);
                row=row with { Zones=areas.Where(a=>a.Areas.Any(g=>g.Covers(point))).Select(a=>a.Zone.Name).ToArray() };
            }
            rows.Add(row);
        }
        var currentZones=await zoneQuery.Take(201).ToArrayAsync(ct);
        if(!zones.SequenceEqual(currentZones)) throw new ManagementException(409,"Геозони змінилися. Сформуйте звіт повторно.");
        var result=new ModuleStateData(at,rows.ToArray(),skipped.ToArray()); await Verify(actor,result,ct); return result;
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
        var status=p==null?"Немає GPS-даних":last.Ambiguous?"Неоднозначні GPS-дані":age<0?"Некоректний час":!valid?"Некоректні координати":p.Speed is null or <0?"Швидкість невідома":
            age>(p.Speed>5?900:36000)?"Застарілі GPS-дані":p.Speed>5?"Рух (останні дані)":"Стоїть (останні дані)";
        return new(vehicle,module,p?.Time,age,status,last.Ambiguous?null:p?.Speed,last.Ambiguous?null:p?.Satellites,valid?p!.Latitude:null,valid?p!.Longitude:null,
            last.Ambiguous?null:p?.Battery,last.Ambiguous?null:p?.Onboard,[]);
    }
    public static byte[] Excel(ModuleStateData data,CancellationToken ct=default)
    {
        using var book=new XLWorkbook(); var sheet=book.AddWorksheet("Стан GPS-модулів");
        sheet.Style.Font.FontName="Calibri"; sheet.Style.Font.FontSize=11; sheet.Columns(1,12).Width=23;
        sheet.Range(1,1,1,12).Merge().Value="Звіт по стану GPS-модулів"; sheet.Row(1).Height=30; sheet.Row(1).Style.Font.Bold=true; sheet.Row(1).Style.Font.FontSize=18;
        sheet.Range(2,1,2,12).Merge().Value="Станом на: "+data.At.ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture);
        sheet.Range(3,1,3,12).Merge().Value=Note;
        sheet.Range(4,1,4,12).Merge().Value="Час — як у GPS, без конвертації. Живлення/АКБ — збережені значення пристрою; масштаб до вольтів не підтверджено. Немає модуля зараз — не означає відсутність старих GPS-даних.";
        sheet.Range(5,1,5,12).Merge().Value=$"Транспорт: {data.Rows.Length} · Пропущені геозони: {string.Join(", ",data.SkippedZoneIds)}";
        sheet.Rows(3,5).Style.Alignment.WrapText=true; sheet.Rows(3,4).Height=42; sheet.Row(5).Height=30;
        string[] headers=["Транспорт / держ. номер","Модуль зараз / IMEI","Остання GPS-активність","Вік повідомлення","Стан за GPS","Швидкість, км/год","Супутники","Координати","Геозони зараз","Живлення (значення)","АКБ (значення)","Марка / тип / автоколона"];
        for(var c=0;c<headers.Length;c++) sheet.Cell(6,c+1).Value=headers[c];
        var row=7;
        foreach(var item in data.Rows) {
            ct.ThrowIfCancellationRequested(); sheet.Cell(row,1).Value=item.Vehicle.Name+" / "+item.Vehicle.LicenseNo;
            sheet.Cell(row,2).Value=item.Module.Id==null?"Не призначено":$"{item.Module.SerialNo} / {item.Module.Imei}";
            GeozoneReport.SetTime(sheet.Cell(row,3),item.LastTime);
            if(item.AgeSeconds.HasValue) { sheet.Cell(row,4).Value=item.AgeSeconds.Value/86400d; sheet.Cell(row,4).Style.NumberFormat.Format="[h]:mm:ss"; }
            else sheet.Cell(row,4).Value="Немає даних";
            sheet.Cell(row,5).Value=item.Status;
            Number(sheet.Cell(row,6),item.Speed); Number(sheet.Cell(row,7),item.Satellites);
            sheet.Cell(row,8).Value=item.Latitude.HasValue?FormattableString.Invariant($"{item.Latitude}, {item.Longitude}"):"Немає координат";
            sheet.Cell(row,9).Value=string.Join(", ",item.Zones); Number(sheet.Cell(row,10),item.Onboard); Number(sheet.Cell(row,11),item.Battery);
            sheet.Cell(row,12).Value=string.Join(" / ",new[]{item.Vehicle.Brand,item.Vehicle.Type,item.Vehicle.Motorcade}.Where(s=>!string.IsNullOrEmpty(s))); row++;
        }
        GeozoneReport.Finish(sheet,12,row-1); sheet.SheetView.FreezeRows(6); sheet.PageSetup.PaperSize=XLPaperSize.A4Paper; sheet.PageSetup.PageOrientation=XLPageOrientation.Landscape;
        sheet.PageSetup.FitToPages(1,0); sheet.PageSetup.SetRowsToRepeatAtTop(1,6); sheet.PageSetup.Margins.Left=.25; sheet.PageSetup.Margins.Right=.25; sheet.PageSetup.Footer.Center.AddText(XLHFPredefinedText.PageNumber);
        using var stream=new MemoryStream(); ct.ThrowIfCancellationRequested(); book.SaveAs(stream); ct.ThrowIfCancellationRequested(); return stream.ToArray();
    }
    private static void Number(IXLCell cell,int? value) { if(value.HasValue) cell.Value=value.Value; else cell.Value="Немає даних"; }
}
