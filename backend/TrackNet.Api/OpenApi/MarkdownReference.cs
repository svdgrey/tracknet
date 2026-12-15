namespace TrackNet.Api;

internal static class MarkdownReference
{
    private static readonly System.Reflection.Assembly Assembly = typeof(MarkdownReference).Assembly;
    private const string Prefix = "TrackNet.Api.OpenApi.";
    public static string Overview { get; } = Read(Prefix + "Overview.md");
    public static IReadOnlyDictionary<string, (string Summary, string Description)> Operations { get; } = Load();

    private static string Read(string name)
    {
        using var reader = new StreamReader(Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Missing API documentation resource {name}."));
        return reader.ReadToEnd().ReplaceLineEndings("\n").Trim();
    }

    private static Dictionary<string, (string, string)> Load()
    {
        var entries = new Dictionary<string, (string, string)>();
        foreach (var name in Assembly.GetManifestResourceNames()
                     .Where(n => n.StartsWith(Prefix) && n.EndsWith(".md") && n != Prefix + "Overview.md"))
        {
            // Level two headings are operation keys. Use level three for sections within a description.
            foreach (var section in Read(name).Split("\n## ").Skip(1))
            {
                var parts = section.Split("\n\n", 3, StringSplitOptions.TrimEntries);
                if (parts.Length != 3 || parts.Any(string.IsNullOrWhiteSpace) ||
                    !entries.TryAdd(parts[0], (parts[1], parts[2])))
                    throw new InvalidOperationException($"Malformed or duplicate API entry in {name}: {parts[0]}");
            }
        }
        return entries;
    }
}
