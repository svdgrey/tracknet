using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection.Repositories;

namespace TrackNet.Api.Authentication;

// IXmlRepository is synchronous. Keys live in the same deployment DB across container replacements.
// Database permissions and backups must protect this table as secret key material.
public sealed class PostgresDataProtectionKeys(SessionDatabase database) : IXmlRepository
{
    public IReadOnlyCollection<XElement> GetAllElements()
    {
        database.EnsureSchema(CancellationToken.None).GetAwaiter().GetResult();
        using var command = database.Source.CreateCommand(
            "SELECT xml FROM public.tracknet_data_protection_key ORDER BY id");
        using var reader = command.ExecuteReader();
        var elements = new List<XElement>();
        while (reader.Read()) elements.Add(XElement.Parse(reader.GetString(0)));
        return elements;
    }

    public void StoreElement(XElement element, string friendlyName)
    {
        database.EnsureSchema(CancellationToken.None).GetAwaiter().GetResult();
        using var command = database.Source.CreateCommand(
            "INSERT INTO public.tracknet_data_protection_key(friendly_name, xml) VALUES ($1, $2)");
        command.Parameters.AddWithValue(friendlyName);
        command.Parameters.AddWithValue(element.ToString(SaveOptions.DisableFormatting));
        command.ExecuteNonQuery();
    }
}
