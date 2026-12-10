using System.Security.Cryptography;
using System.Text;

namespace TrackNet.Data.Migrations;

public sealed record DatabaseMigration(int Version, string Name, string Sql)
{
    // Git may check out SQL with CRLF on Windows and LF in Linux containers.
    public string Checksum => Convert.ToHexStringLower(SHA256.HashData(
        Encoding.UTF8.GetBytes(Sql.Replace("\r\n", "\n").Trim())));
}
