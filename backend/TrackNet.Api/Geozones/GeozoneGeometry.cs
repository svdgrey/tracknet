using System.Text.Json;
using NetTopologySuite.Geometries;
using TrackNet.Api.Users;

namespace TrackNet.Api.Geozones;

public static class GeozoneGeometry
{
    public const string Empty = "{\"type\":\"FeatureCollection\",\"features\":[]}";
    private static ManagementException Invalid() => new(400, "Перевірте межі геозони: замкнені полігони без самоперетинів, коректні координати та отвори.");
    public static void Validate(string? shapes)
    {
        Parse(shapes);
        using var document = JsonDocument.Parse(shapes!);
        if (!document.RootElement.TryGetProperty("visibility", out var visibility)) return;
        ManagementException InvalidZoom() => new(400, "Перевірте мінімальний і максимальний зум карти (0–19).");
        if (visibility.ValueKind != JsonValueKind.Object) throw InvalidZoom();
        int? ReadZoom(string key)
        {
            if (!visibility.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null) return null;
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var zoom) || zoom is < 0 or > 19) throw InvalidZoom();
            return zoom;
        }
        var min = ReadZoom("minZoom"); var max = ReadZoom("maxZoom");
        if (min.HasValue && max.HasValue && min > max) throw InvalidZoom();
    }
    public static Geometry[] Parse(string? shapes)
    {
        if (shapes == null || shapes.Length > 500000) throw Invalid();
        try
        {
            using var document = JsonDocument.Parse(shapes, new JsonDocumentOptions { MaxDepth = 16 });
            var root = document.RootElement;
            if (root.GetProperty("type").GetString() != "FeatureCollection") throw Invalid();
            var features = root.GetProperty("features");
            if (features.ValueKind != JsonValueKind.Array || features.GetArrayLength() > 100) throw Invalid();
            var factory = new GeometryFactory(); var count = 0; var result = new List<Geometry>();
            LinearRing Ring(JsonElement value)
            {
                if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() < 4 || value.GetArrayLength() > 5000) throw Invalid();
                var points = new List<Coordinate>();
                foreach (var position in value.EnumerateArray())
                {
                    if (++count > 5000 || position.ValueKind != JsonValueKind.Array || position.GetArrayLength() != 2) throw Invalid();
                    var x = position[0].GetDouble(); var y = position[1].GetDouble();
                    if (!double.IsFinite(x) || !double.IsFinite(y) || x is < -180 or > 180 || y is < -90 or > 90) throw Invalid();
                    points.Add(new Coordinate(x, y));
                }
                if (!points[0].Equals2D(points[^1])) throw Invalid();
                return factory.CreateLinearRing(points.ToArray());
            }
            Polygon Polygon(JsonElement value)
            {
                if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() is < 1 or > 100) throw Invalid();
                var rings = value.EnumerateArray().Select(Ring).ToArray();
                var polygon = factory.CreatePolygon(rings[0], rings.Skip(1).ToArray());
                if (!polygon.IsValid || polygon.Area <= 0) throw Invalid();
                return polygon;
            }
            foreach (var feature in features.EnumerateArray())
            {
                if (feature.GetProperty("type").GetString() != "Feature") throw Invalid();
                var geometry = feature.GetProperty("geometry"); var coordinates = geometry.GetProperty("coordinates");
                switch (geometry.GetProperty("type").GetString())
                {
                    case "Polygon": result.Add(Polygon(coordinates)); break;
                    case "MultiPolygon":
                        if (coordinates.ValueKind != JsonValueKind.Array || coordinates.GetArrayLength() is < 1 or > 100) throw Invalid();
                        var multi = factory.CreateMultiPolygon(coordinates.EnumerateArray().Select(Polygon).ToArray());
                        if (!multi.IsValid) throw Invalid();
                        result.Add(multi);
                        break;
                    default: throw Invalid();
                }
            }
            return result.ToArray();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or ArgumentException or OverflowException)
        { throw Invalid(); }
    }
}
