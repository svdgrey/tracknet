namespace TrackNet.Api.Monitoring;

public sealed record TileSource
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Url { get; init; } = "";
    public string Attribution { get; init; } = "";
    public string? AttributionUrl { get; init; }
    public int MinZoom { get; init; }
    public int MaxZoom { get; init; } = 19;
    public int? MaxNativeZoom { get; init; }
    public bool Main { get; init; }
    public double? Opacity { get; init; }
    public bool Enabled { get; init; } = true;
}
public sealed record MapSourceConfig(string? DefaultSource, TileSource[] Sources);
public static class MapSources
{
    public static MapSourceConfig Read(IConfiguration configuration)
    {
        // Gateway deployments expose only the authorized TrackNet URL, even with a legacy Sources array.
        if (configuration["Map:TileUpstream"] is { } upstream)
        {
            if (string.IsNullOrWhiteSpace(upstream)) return new(null, []);
            return new("osm", [new TileSource
            {
                Id = "osm", Name = configuration["Map:TileName"] ?? "OpenStreetMap",
                Url = MapTiles.Path, Main = true, Opacity = 1,
                MaxZoom = MapTiles.MaxZoom, MaxNativeZoom = MapTiles.MaxZoom,
                Attribution = configuration["Map:Attribution"] ?? "© OpenStreetMap contributors",
                AttributionUrl = "https://www.openstreetmap.org/copyright"
            }]);
        }
        var section=configuration.GetSection("Map:Sources");
        var sources=section.Get<TileSource[]>();
        if(sources==null) sources=[new(){Id="osm",Name="OpenStreetMap",Url=configuration["Map:TileUrl"]??"https://tile.openstreetmap.org/{z}/{x}/{y}.png",Attribution=configuration["Map:Attribution"]??"© OpenStreetMap contributors",AttributionUrl=configuration["Map:AttributionUrl"]??"https://www.openstreetmap.org/copyright"}];
        if(sources.Count(s=>s.Main)>1)throw new InvalidOperationException("Only one Map:Sources entry may have Main=true.");
        var main=sources.FirstOrDefault(s=>s.Main && s.Enabled)?.Id ?? sources.FirstOrDefault(s=>s.Enabled)?.Id;
        sources=sources.Select(s=>s with {Main=s.Id==main,Opacity=s.Opacity ?? (s.Id==main?1:0.5)}).ToArray();
        var ids=new HashSet<string>(StringComparer.Ordinal);
        foreach(var s in sources)
        {
            if(string.IsNullOrWhiteSpace(s.Id) || s.Id is "__proto__" or "constructor" or "prototype" || !ids.Add(s.Id) || string.IsNullOrWhiteSpace(s.Name) || !ValidUrl(s.Url,true) || s.MinZoom<0 || s.MaxZoom>24 || s.MinZoom>s.MaxZoom || s.MaxNativeZoom is int native && (native<s.MinZoom || native>s.MaxZoom) || s.Opacity is not double opacity || !double.IsFinite(opacity) || opacity<0 || opacity>1 || s.AttributionUrl is {Length:>0} link && !ValidUrl(link,false))
                throw new InvalidOperationException("Invalid Map:Sources configuration. Check IDs, URLs and zoom limits.");
        }
        sources=sources.Where(s=>s.Enabled).ToArray();
        return new(main,sources);
    }
    private static bool ValidUrl(string value,bool tile)
    {
        if(string.IsNullOrWhiteSpace(value) || value.Contains('\\') || value.Any(char.IsControl))return false;
        if(tile && (!value.Contains("{z}") || !value.Contains("{x}") || !(value.Contains("{y}") || value.Contains("{-y}"))))return false;
        if(value.StartsWith('/') && !value.StartsWith("//"))return tile && !value.Contains('#');
        return Uri.TryCreate(value.Replace("{s}","a").Replace("{z}","0").Replace("{x}","0").Replace("{y}","0").Replace("{-y}","0").Replace("{r}",""),UriKind.Absolute,out var uri) && uri.Scheme is "http" or "https" && string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Fragment);
    }
}
