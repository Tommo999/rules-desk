using System.IO;
using System.Text.Json;

namespace RulesDesk;

internal sealed record RuleReference(string Title, string Source, Uri Url, string? Reason, string[] Aliases)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplaySummary => string.IsNullOrWhiteSpace(Reason) ? "Open the linked source for the rule." : Reason;
}

internal static class RuleReferenceStore
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    public static string ImportedPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RulesDesk", "ImportedReferences.json");

    public static RuleReference[] Read(Stream stream, bool requireSummary = true)
    {
        RuleReference[]? entries = JsonSerializer.Deserialize<RuleReference[]>(stream, Json);
        if (entries is null || entries.Any(entry =>
                entry is null || string.IsNullOrWhiteSpace(entry.Title) || string.IsNullOrWhiteSpace(entry.Source)
                || (requireSummary && string.IsNullOrWhiteSpace(entry.Reason)) || entry.Url is not { IsAbsoluteUri: true }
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

    public static int Install(IReadOnlyCollection<RuleReference> incoming, string? destination = null)
    {
        if (incoming.Count == 0)
            throw new InvalidDataException("Select at least one reference to install.");

        destination ??= ImportedPath;
        using var installLock = OpenWriteLock(destination);
        RuleReference[] existing = File.Exists(destination) ? ReadFile(destination) : [];
        RuleReference[] merged = Merge(existing.Concat(incoming));
        WriteJson(destination, merged, overwrite: true);
        return merged.Length;
    }

    public static FileStream OpenWriteLock(string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
        return File.Open($"{destination}.lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
    }

    public static void WriteJson<T>(string path, T data, bool overwrite)
    {
        string temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var output = File.Open(temp, FileMode.CreateNew))
                JsonSerializer.Serialize(output, data, Json);
            File.Move(temp, path, overwrite);
        }
        finally { File.Delete(temp); }
    }

    // Keep the first reference and fill a missing summary from an imported entry.
    public static RuleReference[] Merge(IEnumerable<RuleReference> entries) =>
        entries.GroupBy(entry => entry.Url.AbsoluteUri, StringComparer.Ordinal)
            .Select(group => group.First() with
            {
                Reason = group.FirstOrDefault(entry => !string.IsNullOrWhiteSpace(entry.Reason))?.Reason,
                Aliases = group.SelectMany(entry => entry.Aliases.Prepend(entry.Title))
                    .Where(alias => !string.Equals(alias, group.First().Title, StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
            }).ToArray();
}
