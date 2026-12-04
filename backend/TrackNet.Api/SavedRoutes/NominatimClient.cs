using System.Globalization;
using System.Net;
using System.Text.Json;
using TrackNet.Api.Users;

namespace TrackNet.Api.SavedRoutes;

public sealed record StopAddress(string City,string Road,string HouseNumber,string Suburb="",string Postcode="")
{
    public string LegacyAddress {
        get {
            var address=string.Join(", ",new[]{Suburb,Road}.Where(s=>!string.IsNullOrEmpty(s)));
            if(!string.IsNullOrEmpty(HouseNumber))address+=(address.Length>0?" ":"")+HouseNumber;
            if(!string.IsNullOrEmpty(Postcode))address+=(address.Length>0?", ":"")+Postcode;
            return address;
        }
    }
}
public sealed record AddressQuery(string? Query, bool IncludeGeometry = false);
public sealed record AddressResult(string Name, double Lat, double Lng, JsonElement? Geometry = null);

public sealed class NominatimClient(HttpClient http, IConfiguration configuration)
{
    public async Task<StopAddress?> ReverseStop(decimal latitude,decimal longitude,CancellationToken ct)
    {
        if(latitude is < -90 or > 90 || longitude is < -180 or > 180)return null;
        if(!Uri.TryCreate(configuration["Geocoding:BaseUrl"],UriKind.Absolute,out var endpoint)||endpoint.Scheme is not ("http" or "https")||!string.IsNullOrEmpty(endpoint.UserInfo)||!string.IsNullOrEmpty(endpoint.Query)||!string.IsNullOrEmpty(endpoint.Fragment)||endpoint.Host.Equals("nominatim.openstreetmap.org",StringComparison.OrdinalIgnoreCase))return null;
        var url=endpoint.AbsoluteUri.TrimEnd('/')+FormattableString.Invariant($"/reverse?format=json&lat={latitude}&lon={longitude}&accept-language=ua&zoom=18&addressdetails=1");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(TimeSpan.FromSeconds(2));
        try{
            using var response=await http.GetAsync(url,deadline.Token);if(!response.IsSuccessStatusCode)return null;
            using var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync(deadline.Token));
            if(!json.RootElement.TryGetProperty("address",out var address)||address.ValueKind!=JsonValueKind.Object)return null;
            string Field(string key)=>address.TryGetProperty(key,out var value)&&value.ValueKind==JsonValueKind.String?value.GetString()??"":"";
            return new(Field("city"),Field("road"),Field("house_number"),Field("suburb"),Field("postcode"));
        }catch(OperationCanceledException)when(!ct.IsCancellationRequested){return null;}
        catch(Exception ex)when(ex is HttpRequestException or JsonException){return null;}
    }
    public async Task<string?> Reverse(decimal latitude, decimal longitude, CancellationToken ct)
    {
        if (!Uri.TryCreate(configuration["Geocoding:BaseUrl"], UriKind.Absolute, out var endpoint) || endpoint.Scheme is not ("http" or "https") ||
            !string.IsNullOrEmpty(endpoint.UserInfo) || !string.IsNullOrEmpty(endpoint.Query) || !string.IsNullOrEmpty(endpoint.Fragment) ||
            endpoint.Host.Equals("nominatim.openstreetmap.org", StringComparison.OrdinalIgnoreCase)) return null;
        var url = new Uri(endpoint.AbsoluteUri.TrimEnd('/') + FormattableString.Invariant($"/reverse?format=jsonv2&accept-language=uk&lat={latitude}&lon={longitude}"));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            using var response = await http.GetAsync(url, timeout.Token);
            if (!response.IsSuccessStatusCode) return null;
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            if (!document.RootElement.TryGetProperty("display_name", out var value) || value.ValueKind != JsonValueKind.String) return null;
            var name = value.GetString(); return string.IsNullOrWhiteSpace(name) || name.Length > 1000 ? null : name;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException) { return null; }
    }
    public async Task<AddressResult[]> Search(AddressQuery input, CancellationToken ct)
    {
        var query = input.Query?.Trim();
        if (query == null || query.Length is < 2 or > 200 || query.Any(char.IsControl))
            throw new ManagementException(400, "Вкажіть адресу від 2 до 200 символів.");
        if (!Uri.TryCreate(configuration["Geocoding:BaseUrl"], UriKind.Absolute, out var endpoint) || endpoint.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(endpoint.UserInfo) || !string.IsNullOrEmpty(endpoint.Query) || !string.IsNullOrEmpty(endpoint.Fragment) || endpoint.Host.Equals("nominatim.openstreetmap.org", StringComparison.OrdinalIgnoreCase))
            throw new ManagementException(503, "Сервіс пошуку адрес не налаштований. Потрібен власний сервер Nominatim.");
        var url = new Uri(endpoint.AbsoluteUri.TrimEnd('/') + "/search?format=jsonv2&limit=8&addressdetails=0&accept-language=uk" + (input.IncludeGeometry ? "&polygon_geojson=1" : "") + "&q=" + Uri.EscapeDataString(query));
        try
        {
            using var response = await http.GetAsync(url, ct);
            if (response.StatusCode == HttpStatusCode.TooManyRequests) throw new ManagementException(429, "Сервіс пошуку перевантажений. Повторіть пошук пізніше.");
            if (!response.IsSuccessStatusCode) throw new ManagementException(502, "Сервіс пошуку адрес тимчасово недоступний.");
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() > 8) throw Invalid();
            return root.EnumerateArray().Select(item =>
            {
                var name = item.GetProperty("display_name").GetString();
                if (string.IsNullOrWhiteSpace(name) || name.Length > 1000 ||
                    !double.TryParse(item.GetProperty("lat").GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var lat) ||
                    !double.TryParse(item.GetProperty("lon").GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var lng) ||
                    !double.IsFinite(lat) || !double.IsFinite(lng) || Math.Abs(lat) > 90 || Math.Abs(lng) > 180) throw Invalid();
                return new AddressResult(name, lat, lng, input.IncludeGeometry ? Polygon(item) : null);
            }).ToArray();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new ManagementException(504, "Сервіс пошуку не відповів вчасно. Спробуйте ще раз."); }
        catch (HttpRequestException) { throw new ManagementException(502, "Сервіс пошуку адрес тимчасово недоступний."); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException) { throw Invalid(); }
    }
    private static ManagementException Invalid() => new(502, "Сервіс повернув некоректні результати пошуку.");
    private static JsonElement? Polygon(JsonElement item)
    {
        if (!item.TryGetProperty("geojson", out var geometry) || geometry.ValueKind != JsonValueKind.Object ||
            !geometry.TryGetProperty("type", out var type) || type.GetString() != "Polygon") return null;
        var rings = geometry.GetProperty("coordinates");
        if (rings.ValueKind != JsonValueKind.Array || rings.GetArrayLength() is < 1 or > 100) throw Invalid();
        var count=0;
        foreach(var ring in rings.EnumerateArray())
        {
            if(ring.ValueKind!=JsonValueKind.Array || ring.GetArrayLength()<4 || (count+=ring.GetArrayLength())>10000) throw Invalid();
            foreach(var coordinate in ring.EnumerateArray())
            {
                if(coordinate.ValueKind!=JsonValueKind.Array || coordinate.GetArrayLength()!=2 ||
                    !coordinate[0].TryGetDouble(out var lng) || !coordinate[1].TryGetDouble(out var lat) ||
                    !double.IsFinite(lng) || !double.IsFinite(lat) || Math.Abs(lng)>180 || Math.Abs(lat)>90) throw Invalid();
            }
            if(ring[0][0].GetDouble()!=ring[ring.GetArrayLength()-1][0].GetDouble() || ring[0][1].GetDouble()!=ring[ring.GetArrayLength()-1][1].GetDouble()) throw Invalid();
        }
        return JsonSerializer.SerializeToElement(new {type="Polygon",coordinates=rings});
    }
}
