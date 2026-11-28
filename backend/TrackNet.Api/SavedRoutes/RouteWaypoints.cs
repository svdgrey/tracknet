using System.Text.Json;
using TrackNet.Api.Users;

namespace TrackNet.Api.SavedRoutes;

public static class RouteWaypoints
{
    public const string Empty = "[]";
    private static ManagementException Invalid() => new(400, "Перевірте точки маршруту: широта від -90 до 90, довгота від -180 до 180; не більше 500 точок.");
    public static void Validate(string? data)
    {
        if (data == null || data.Length > 250000) throw Invalid();
        if (data == "") return; // Legacy routes were created with an empty string.
        try
        {
            using var document = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 16 });
            var points = document.RootElement;
            if (points.ValueKind != JsonValueKind.Array || points.GetArrayLength() > 500) throw Invalid();
            foreach (var point in points.EnumerateArray())
            {
                if (point.ValueKind != JsonValueKind.Object) throw Invalid();
                var location = point.GetProperty("latLng");
                if (location.ValueKind != JsonValueKind.Null)
                {
                    var lat = location.GetProperty("lat").GetDouble();
                    var lng = location.GetProperty("lng").GetDouble();
                    if (!double.IsFinite(lat) || !double.IsFinite(lng) || lat is < -90 or > 90 || lng is < -180 or > 180) throw Invalid();
                }
                if (point.TryGetProperty("name", out var name) && (name.ValueKind != JsonValueKind.String || name.GetString()!.Length > 1000)) throw Invalid();
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
        { throw Invalid(); }
    }
}
