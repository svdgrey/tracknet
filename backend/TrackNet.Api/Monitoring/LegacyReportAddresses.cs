using TrackNet.Api.SavedRoutes;
namespace TrackNet.Api.Monitoring;

// A report-scoped cache removes repeated HTTP lookups without changing the address fields.
public sealed class LegacyReportAddresses(NominatimClient? geocoder,LegacyReportZones? zones=null)
{
    private readonly Dictionary<(decimal,decimal),StopAddress> cache=[];
    public async Task<StopAddress?> Parts(decimal? latitude,decimal? longitude,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(latitude==null||longitude==null||geocoder==null)return null;
        var key=(latitude.Value,longitude.Value);
        if(cache.TryGetValue(key,out var value))return value;
        value=await geocoder.ReverseStop(key.Item1,key.Item2,ct);
        if(value!=null)cache[key]=value;
        return value;
    }
    public async Task<string> Resolve(decimal? latitude,decimal? longitude,CancellationToken ct)=>
        zones?.Name(latitude,longitude)??(await Parts(latitude,longitude,ct))?.LegacyAddress??"";
}
