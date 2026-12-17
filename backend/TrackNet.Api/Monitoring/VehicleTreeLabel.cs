using Microsoft.EntityFrameworkCore;
using TrackNet.Data;
using TrackNet.Data.Entities;
using System.Text.RegularExpressions;

namespace TrackNet.Api.Monitoring;

public static class VehicleTreeLabel
{
    public sealed class TreeRow
    {
        public required Vehicle Vehicle { get; init; }
        public required string?[] Values { get; init; }
    }

    internal static Task<string?> Pattern(TrackNetDbContext db, int actor, CancellationToken ct) =>
        db.Principals.Where(p => p.Id == actor && p.Enabled)
            .Select(p => p.Group == null ? null : p.Group.VehiclePattern).SingleOrDefaultAsync(ct);

    public static IQueryable<TreeRow> Rows(IQueryable<Vehicle> visible, bool includeModule) =>
        visible.OrderBy(v => v.Name).ThenBy(v => v.Id).Select(v => new TreeRow {
            Vehicle = v,
            Values = new string?[] { v.Name, !includeModule || v.Module == null ? null : v.Module.SerialNo, v.AssembleYear, v.Vincode,
                v.LicenseNo, v.DriverFullname, v.DriverPhone, v.Brand == null ? null : v.Brand.Value,
                v.Type == null ? null : v.Type.Value, v.Dept == null ? null : v.Dept.Value,
                v.Area == null ? null : v.Area.Value, v.Color == null ? null : v.Color.Value, v.Motorcade == null ? null : v.Motorcade.Value }
        });

    internal static string?[] SearchValues(string?[] values) => new[] { values[0], values[1], values[3], values[4], values[5], values[6], values[7], values[8], values[9], values[10], values[12] };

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
