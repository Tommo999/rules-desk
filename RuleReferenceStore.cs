using System.IO;
using System.Text.Json;

namespace RulesDesk;

internal sealed record RuleReference(string Title, string Source, Uri Url, string Reason, string[] Aliases);

internal static class RuleReferenceStore
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    public static string ImportedPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RulesDesk", "ImportedReferences.json");

    public static RuleReference[] Read(Stream stream)
    {
        RuleReference[]? entries = JsonSerializer.Deserialize<RuleReference[]>(stream, Json);
        if (entries is null || entries.Any(entry =>
                entry is null || string.IsNullOrWhiteSpace(entry.Title) || string.IsNullOrWhiteSpace(entry.Source)
                || string.IsNullOrWhiteSpace(entry.Reason) || entry.Url is not { IsAbsoluteUri: true }
                || entry.Url.Scheme != Uri.UriSchemeHttps || entry.Aliases is null
                || entry.Aliases.Any(string.IsNullOrWhiteSpace)))
            throw new InvalidDataException("Each reference needs a title, source, summary, HTTPS link, and aliases array.");
        return entries;
    }

    public static RuleReference[] ReadFile(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return Read(stream);
    }

    // Keep the first entry's wording and combine phrases for the same destination.
    public static RuleReference[] Merge(IEnumerable<RuleReference> entries) =>
        entries.GroupBy(entry => entry.Url.AbsoluteUri, StringComparer.Ordinal)
            .Select(group => group.First() with
            {
                Aliases = group.SelectMany(entry => entry.Aliases.Prepend(entry.Title))
                    .Where(alias => !string.Equals(alias, group.First().Title, StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
            }).ToArray();
}
