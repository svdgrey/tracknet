using System.Globalization;
using System.Text;
using TrackNet.Gps;

namespace TrackNet.Collectors.Gl200;

// GL200 @Tracker Air Interface Protocol V1.00, sections 3.3.1.1, GTVER, 3.4 and 3.5.
public sealed record Gl200Packet(string Imei, string Protocol, string Count, bool Heartbeat,
    GpsDeviceDetails Details, bool Passport, GpsRecord[] Positions)
{
    public const int MaxLength = 16384;
    public string Reply => Heartbeat ? $"+SACK:GTHBD,{Protocol},{Count}$" : $"+SACK:{Count}$";
    private static InvalidDataException Invalid() => new("Invalid or unsupported GL200 message.");
    private static int Integer(string value, int min, int max)
        => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number >= min && number <= max ? number : throw Invalid();
    private static decimal Number(string value, decimal min, decimal max)
        => decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) && number >= min && number <= max ? number : throw Invalid();
    private static DateTimeOffset Time(string value)
        => DateTimeOffset.TryParseExact(value, "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time) ? time : throw Invalid();
    private static bool Hex(string value, int length) => value.Length == length && value.All(Uri.IsHexDigit);
    private static string Version(string value)
    {
        if (!Hex(value, 4)) throw Invalid();
        return FormattableString.Invariant($"{Convert.ToByte(value[..2], 16)}.{Convert.ToByte(value[2..], 16)}");
    }
    public static Gl200Packet Parse(string message)
    {
        if (message.Length > MaxLength || !message.EndsWith('$') || message.Any(c => c < 32 || c > 126)) throw Invalid();
        var colon = message.IndexOf(':');
        if (colon < 0) throw Invalid();
        var prefix = message[..colon];
        var f = message[(colon + 1)..^1].Split(',');
        if (f.Length < 6 || !Hex(f[1], 6) || f[2].Length != 15 || f[2].Any(c => c is < '0' or > '9') || f[3].Length > 10 || !Hex(f[^1], 4)) throw Invalid();
        _ = Time(f[^2]);
        var heartbeat = prefix == "+ACK" && f[0] == "GTHBD";
        var details = new GpsDeviceDetails("Queclink", f[1].StartsWith("02", StringComparison.Ordinal) ? "GL200" : null, null, Imei: f[2], PreserveKnownDeviceName: true);
        if (heartbeat)
        {
            if (f.Length != 6) throw Invalid();
            return new(f[2], f[1], f[^1], true, details, false, []);
        }
        if (prefix is not ("+RESP" or "+BUFF")) throw Invalid();
        if (f[0] == "GTVER")
        {
            if (f.Length != 9 || f[4] != "GL200") throw Invalid();
            details = details with { DeviceName = $"GL200 (HW {Version(f[6])})", FirmwareVersion = Version(f[5]), PreserveKnownDeviceName = false };
            return new(f[2], f[1], f[^1], false, details, true, []);
        }
        var eventId = f[0] switch { "GTFRI" => 1, "GTGEO" => 2, "GTSPD" => 3, "GTSOS" => 4, "GTRTL" => 5, "GTPNL" => 6, "GTNMR" => 7, _ => throw Invalid() };
        if (f.Length < 10) throw Invalid();
        _ = Integer(f[4], 0, 4);
        var reportType = Integer(f[5], 0, 1);
        var count = Integer(f[6], 0, 15);
        if ((f[0] != "GTFRI" && count != 1) || f.Length != 10 + 12 * count) throw Invalid();
        var battery = f[^3].Length == 0 ? (byte)0 : (byte)Integer(f[^3], 0, 100);
        var records = new List<GpsRecord>();
        for (var i = 0; i < count; i++)
        {
            var p = 7 + 12 * i;
            var hdop = Integer(f[p], 0, 50);
            // No-fix reports may omit GPS fields. They still require an explicit GPS timestamp.
            decimal Read(int offset, decimal min, decimal max) => hdop == 0 && f[p + offset].Length == 0 ? 0 : Number(f[p + offset], min, max);
            var speed = (int)decimal.Floor(Read(1, 0, 999.9m));
            var direction = hdop == 0 && f[p + 2].Length == 0 ? 0 : Integer(f[p + 2], 0, 65535);
            var altitude = (int)Read(3, -99999.9m, 99999.9m);
            var lon = Read(4, decimal.MinValue, decimal.MaxValue); var lat = Read(5, decimal.MinValue, decimal.MaxValue);
            var time = Time(f[p + 6]);
            for (var cell = 7; cell <= 10; cell++) if (f[p + cell].Length != 0 && !Hex(f[p + cell], 4)) throw Invalid();
            if (f[p + 11] != "00") throw Invalid();
            // The legacy collector mapped HDOP to synthetic 3/12 satellites. Preserve that convention;
            // zero HDOP explicitly means no fix, not twelve satellites.
            var satellites = hdop == 0 ? 0 : hdop >= 2 ? 3 : 12;
            ushort state = (ushort)(0xE0 | (hdop > 0 ? 0x300 : 0x200) | (prefix == "+BUFF" ? 8 : 0) | (eventId == 4 ? 16 : 0) | ((reportType == 1 ? 2 : 1) << 10));
            byte inputs = eventId == 4 ? (byte)0x40 : (byte)0;
            // Do not include send time/counter/archive prefix: retries must have identical telemetry.
            var raw = string.Join(',', f.Skip(p).Take(12)) + "," + f[^3];
            var telemetry = new GpsTelemetry("gl200", eventId, eventId == 4 ? 2 : 0, altitude, [new(0, Convert.ToHexString(Encoding.ASCII.GetBytes(raw)))]);
            var record = new GpsRecord(time, lat, lon, direction, satellites, hdop == 0 ? null : speed,
                Telemetry: telemetry, LegacyInputs: new(state, inputs, inputs, 0, battery, 0, 0));
            records.Add(record);
        }
        return new(f[2], f[1], f[^1], false, details, false, records.ToArray());
    }
}
