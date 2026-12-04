using System.Globalization;
using System.Text.Json;
using TrackNet.Api.Users;

namespace TrackNet.Api.SavedRoutes;

public sealed record RoadPoint(double? Lat, double? Lng);
public sealed record RoadRequest(RoadPoint?[]? Points);
public sealed record RoadStep(string Name, string Type, string? Modifier, int? Exit, double Distance, double Duration);
public sealed record RoadResult(double[][] Coordinates, double Distance, double Duration, RoadStep[] Steps, double[][][]? Legs = null);

public sealed class OsrmClient(HttpClient http, IConfiguration configuration)
{
    public async Task<RoadResult> Calculate(RoadRequest input, CancellationToken ct)
    {
        var points = input.Points;
        if (points == null || points.Length is < 2 or > 100 || points.Any(p => p?.Lat is not double lat || p.Lng is not double lng || !double.IsFinite(lat) || !double.IsFinite(lng) || Math.Abs(lat) > 90 || Math.Abs(lng) > 180))
            throw new ManagementException(400, "Вкажіть від 2 до 100 точок із коректними координатами.");
        if (!Uri.TryCreate(configuration["Routing:BaseUrl"], UriKind.Absolute, out var endpoint) || endpoint.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(endpoint.UserInfo) || !string.IsNullOrEmpty(endpoint.Query) || !string.IsNullOrEmpty(endpoint.Fragment))
            throw new ManagementException(503, "Сервіс розрахунку маршруту не налаштований.");
        var coordinates = string.Join(';', points.Select(p => p!.Lng!.Value.ToString("G", CultureInfo.InvariantCulture) + "," + p.Lat!.Value.ToString("G", CultureInfo.InvariantCulture)));
        var url = new Uri(endpoint.AbsoluteUri.TrimEnd('/') + "/route/v1/driving/" + coordinates + "?overview=full&geometries=geojson&steps=true&alternatives=false&generate_hints=false&radiuses=" + string.Join(';', points.Select(_ => "1000")));
        try
        {
            using var response = await http.GetAsync(url, ct);
            // Read a bounded response, never return upstream URLs or error text to the browser.
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var root = document.RootElement;
            var code = root.GetProperty("code").GetString();
            if (code is "NoRoute" or "NoSegment") throw new ManagementException(422, "Шлях дорогами не знайдено. Перевірте точки та покриття карти.");
            if (code == "TooBig") throw new ManagementException(422, "Сервіс не підтримує стільки точок. Скоротіть маршрут.");
            if (!response.IsSuccessStatusCode || code != "Ok") throw Invalid();
            var route = root.GetProperty("routes")[0];
            var geometry = route.GetProperty("geometry");
            if (geometry.GetProperty("type").GetString() != "LineString") throw Invalid();
            var raw = geometry.GetProperty("coordinates");
            if (raw.GetArrayLength() is < 2 or > 100000) throw Invalid();
            var line = raw.EnumerateArray().Select(p =>
            {
                if (p.GetArrayLength() != 2) throw Invalid();
                var lng = p[0].GetDouble(); var lat = p[1].GetDouble();
                if (!double.IsFinite(lat) || !double.IsFinite(lng) || Math.Abs(lat) > 90 || Math.Abs(lng) > 180) throw Invalid();
                return new[] { lng, lat };
            }).ToArray();
            var steps = new List<RoadStep>();
            var legs = new List<double[][]>();
            foreach (var leg in route.GetProperty("legs").EnumerateArray())
            {
                var legLine = new List<double[]>();
                foreach (var step in leg.GetProperty("steps").EnumerateArray())
                {
                    if (steps.Count >= 10000) throw Invalid();
                    if(step.TryGetProperty("geometry",out var stepGeometry))
                        foreach(var vertex in stepGeometry.GetProperty("coordinates").EnumerateArray()) {
                            if(vertex.GetArrayLength()!=2||legLine.Count>=100000)throw Invalid();
                            var x=vertex[0].GetDouble();var y=vertex[1].GetDouble();
                            if(!double.IsFinite(x)||!double.IsFinite(y)||Math.Abs(x)>180||Math.Abs(y)>90)throw Invalid();
                            if(legLine.Count==0||legLine[^1][0]!=x||legLine[^1][1]!=y)legLine.Add([x,y]);
                        }
                    var maneuver = step.GetProperty("maneuver");
                    steps.Add(new RoadStep(step.GetProperty("name").GetString() ?? "", maneuver.GetProperty("type").GetString() ?? "",
                        maneuver.TryGetProperty("modifier", out var modifier) ? modifier.GetString() : null,
                        maneuver.TryGetProperty("exit", out var exit) ? exit.GetInt32() : null, Number(step, "distance"), Number(step, "duration")));
                }
                            legs.Add(legLine.ToArray());
            }
            return new RoadResult(line, Number(route, "distance"), Number(route, "duration"), steps.ToArray(),legs.Count==points.Length-1&&legs.All(l=>l.Length>=2)?legs.ToArray():null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new ManagementException(504, "Сервіс розрахунку не відповів вчасно. Спробуйте ще раз."); }
        catch (HttpRequestException) { throw new ManagementException(502, "Сервіс розрахунку тимчасово недоступний."); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException or FormatException or OverflowException) { throw Invalid(); }
    }
    private static ManagementException Invalid() => new(502, "Сервіс повернув некоректний маршрут.");
    private static double Number(JsonElement item, string name)
    {
        var value = item.GetProperty(name).GetDouble();
        return double.IsFinite(value) && value >= 0 ? value : throw Invalid();
    }
}
