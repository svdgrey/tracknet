using System.Globalization;
namespace TrackNet.Api.Monitoring;

public static class LegacyReportExports
{
    public static string Duration(long seconds)=>string.Join(" ",new[]{seconds/3600>0?$"{seconds/3600} ч":null,seconds/60%60>0?$"{seconds/60%60} мин":null}.Where(x=>x!=null));
    private static Dictionary<string,object?> Vehicle(ReportVehicle v)=>new(){["brand"]=v.Brand,["license_no"]=v.LicenseNo,["type"]=v.Type,["motorcade"]=v.Motorcade,["shift"]=v.Dept,["area"]=v.Area,["work_mode"]=v.WorkTime};
    private static Dictionary<string,object?> Period(string from,string to)=>new(){["since_time"]=DateTime.ParseExact(from,"yyyy-MM-dd",CultureInfo.InvariantCulture),["till_time"]=DateTime.ParseExact(to,"yyyy-MM-dd",CultureInfo.InvariantCulture).AddHours(23).AddMinutes(59)};
    public static byte[] Trips(TripReportData report,CancellationToken ct){
        using var book=new LegacyReportWorkbook();var parameters=Period(report.From,report.To);
        if(report.View=="combined"){
            foreach(var total in report.Totals){
                var p=Vehicle(total.Vehicle);foreach(var entry in parameters)p[entry.Key]=entry.Value;
                p["full_trip_time"]=Duration(total.FullTripSeconds??0);p["move_trip_time"]=Duration(total.TripSeconds);p["stops_trip_time"]=Duration((total.FullTripSeconds??0)-total.TripSeconds);
                p["average_speed"]=total.AverageSpeed??0;p["max_speed"]=total.MaxSpeed??0;p["milage"]=(float)(total.DistanceMeters/1000d);p["stops_count"]=total.Trips;
                var index=0;var rows=new List<Dictionary<string,object?>>();
                foreach(var item in report.Rows.Where(r=>r.Vehicle.Id==total.Vehicle.Id)){
                    if(item.Kind=="stop")index++;
                    rows.Add(new(){["step_name"]=$"{(item.Kind=="stop"?"Зупинка":"Рух")} {index}",["begin_time"]=item.Begin,["end_time"]=item.End,["duration"]=Duration(item.DurationSeconds),["milage"]=(float)(item.DistanceMeters/1000d),["average_speed"]=item.AverageSpeed??0,["city"]=item.City,["road"]=item.Road,["house_number"]=item.HouseNumber,["coordinates"]=item.Kind=="stop"?new LegacyReportWorkbook.MapLink(item.Latitude,item.Longitude):null});
                }
                book.Add("vehicles-period-trip-sandm2",$"Події {total.Vehicle.Id}",p,rows,ct);
            }
        }else{
            parameters["selected_time"]=parameters["since_time"];var rows=new List<Dictionary<string,object?>>();
            foreach(var item in report.Summary??[]){var row=Vehicle(item.Vehicle);
                row["begin_trip_time"]=item.Begin;row["end_trip_time"]=item.End;row["begin_trip_address"]=item.BeginLocation;row["end_trip_address"]=item.EndLocation;
                row["begin_trip_city"]=item.BeginCity;row["begin_trip_road"]=item.BeginRoad;row["begin_trip_house_number"]=item.BeginHouse;
                row["end_trip_city"]=item.EndCity;row["end_trip_road"]=item.EndRoad;row["end_trip_house_number"]=item.EndHouse;
                row["begin_coordinates"]=new LegacyReportWorkbook.MapLink(item.BeginLatitude,item.BeginLongitude);row["end_coordinates"]=new LegacyReportWorkbook.MapLink(item.EndLatitude,item.EndLongitude);
                row["milage"]=row["trip_milage"]=(float)(item.DistanceMeters/1000d);rows.Add(row);
            }
            book.Add(report.View=="daily"?"vehicles-trip2":"vehicles-period-trip",report.View=="daily"?"Робочий час":"Пройдений рейс",parameters,rows,ct);
        }
        return book.Save();
    }
    public static byte[] Zones(GeozoneReportData report,CancellationToken ct){
        using var book=new LegacyReportWorkbook();var rows=new List<Dictionary<string,object?>>();
        foreach(var item in report.Rows.Where(r=>r.Event.Kind is "enter" or "exit").OrderBy(r=>r.Event.ZoneId).ThenBy(r=>r.Vehicle.Id).ThenBy(r=>r.Event.Time)){
            var row=Vehicle(item.Vehicle);row["geozone"]=item.Event.ZoneName;row["event_time"]=item.Event.Time;row["event_type"]=item.Event.Kind=="enter"?"в'їзд":"виїзд";rows.Add(row);
        }
        book.Add("geozone-vehicle-departure-arrival-report","Контрольні зони",Period(report.From,report.To),rows,ct);return book.Save();
    }
    public static byte[] ZoneStops(ZoneStopReportData report,CancellationToken ct){
        using var book=new LegacyReportWorkbook();var rows=new List<Dictionary<string,object?>>();
        foreach(var item in report.Rows.OrderBy(r=>r.Zone.Id).ThenBy(r=>r.Vehicle.Id).ThenBy(r=>r.Begin)){
            var row=Vehicle(item.Vehicle);row["geozone"]=item.Zone.Name;row["begin_time"]=item.Begin;row["end_time"]=item.End;row["duration"]=Duration(item.DurationSeconds);rows.Add(row);
        }
        book.Add("geozone-vehicle-stops","Зупинки в зоні",Period(report.From,report.To),rows,ct);return book.Save();
    }
    public static byte[] Modules(ModuleStateData data,CancellationToken ct){
        using var book=new LegacyReportWorkbook();var rows=new List<Dictionary<string,object?>>();
        foreach(var item in data.Rows.Where(r=>r.LastTime!=null)){
            var row=Vehicle(item.Vehicle);row["last_activity"]=item.LastTime!.Value.ToString("HH:mm dd.MM.yyyy")+(string.IsNullOrEmpty(item.ActivityAddress)?"":" "+item.ActivityAddress);
            var age=item.AgeSeconds??0;row["time_passed"]=(age/86400>0?$"{age/86400}.":"")+$"{age/3600%24:00}:{age/60%60:00}";
            row["state"]=item.Status;row["sattelites"]=item.Satellites;row["last_address"]=item.Address;row["onboard_voltage"]=item.Onboard;row["battery_voltage"]=item.Battery;
            row["coordinates"]=new LegacyReportWorkbook.MapLink(item.AddressLatitude,item.AddressLongitude);rows.Add(row);
        }
        book.Add("trackers-state","Стан трекерів",new(){["selected_time"]=data.At},rows,ct);return book.Save();
    }
}
