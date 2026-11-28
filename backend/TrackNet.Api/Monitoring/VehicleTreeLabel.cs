using System.Text.RegularExpressions;

namespace TrackNet.Api.Monitoring;

public static class VehicleTreeLabel
{
    private static readonly string[] Fields = ["Name", "Module", "Year", "Vincode", "License", "DriverName", "DriverPhone", "Brand", "Type", "Dept", "Area", "Color", "MotorCade"];
    public static string Format(string? pattern, string?[] values)
    {
        if (string.IsNullOrEmpty(pattern)) return values[0] ?? "";
        // One pass: field contents are literal text, never additional template instructions.
        return Regex.Replace(pattern, @"\{(Name|Module|Year|Vincode|License|DriverName|DriverPhone|Brand|Type|Dept|Area|Color|MotorCade)\}", match =>
        {
            var index = Array.FindIndex(Fields, field => field.Equals(match.Groups[1].Value, StringComparison.OrdinalIgnoreCase));
            return index < values.Length ? values[index] ?? "" : "";
        }, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}
