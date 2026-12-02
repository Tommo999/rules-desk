using System.IO;
using System.Text.Json;

namespace RulesDesk;

internal sealed record AppPreferences(bool Dark = false, bool Compact = false)
{
    private static readonly string Path = System.IO.Path.Combine(
        System.IO.Path.GetDirectoryName(RuleReferenceStore.ImportedPath)!, "Preferences.json");

    public static AppPreferences Load()
    {
        try
        {
            return File.Exists(Path) ? JsonSerializer.Deserialize<AppPreferences>(File.ReadAllText(Path),
                RuleReferenceStore.Json) ?? new() : new();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    public void Save()
    {
        using var writeLock = RuleReferenceStore.OpenWriteLock(Path);
        RuleReferenceStore.WriteJson(Path, this, overwrite: true);
    }
}

internal static class AliasText
{
    public static string[] Parse(string text) => text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
        .Select(alias => alias.Trim()).Where(alias => alias.Any(char.IsLetterOrDigit))
        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
}

internal static class AliasOverrides
{
    public static readonly string Path = System.IO.Path.Combine(
        System.IO.Path.GetDirectoryName(RuleReferenceStore.ImportedPath)!, "AliasOverrides.json");

    public static Dictionary<string, string[]> Read(string path)
    {
        if (!File.Exists(path))
            return new(StringComparer.Ordinal);
        using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var values = JsonSerializer.Deserialize<Dictionary<string, string[]>>(file, RuleReferenceStore.Json);
        if (values is null || values.Any(pair => pair.Value is null || pair.Value.Any(string.IsNullOrWhiteSpace)))
            throw new InvalidDataException("Saved aliases are not valid.");
        return values;
    }

    public static void Update(string path, Uri url, string[]? aliases)
    {
        using var writeLock = RuleReferenceStore.OpenWriteLock(path);
        var values = Read(path);
        if (aliases is null)
            values.Remove(url.AbsoluteUri);
        else
            values[url.AbsoluteUri] = aliases;
        RuleReferenceStore.WriteJson(path, values, overwrite: true);
    }
}
