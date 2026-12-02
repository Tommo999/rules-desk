using System.Reflection;
using System.Text.RegularExpressions;

namespace RulesDesk;

internal sealed class ReferenceIndex
{
    private static readonly Regex Punctuation = new(@"[^a-z0-9]+", RegexOptions.Compiled);
    private static readonly Regex QuestionCue = new(
        @"(?:^|[.!]\s+)\s*(?:(?:wait|so|okay|hey|then)[,:]?\s+)*(?:does|do|did|can|could|should|would|will|what|when|how|is|are|which|where)\b|" +
        @"\b(?:rules? question|look up|check the rule|remind me|what's the dc)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly (RuleReference Reference, string[] Phrases)[] entries;
    public string? ImportError { get; }

    public ReferenceIndex() : this(RuleReferenceStore.ImportedPath) { }

    internal ReferenceIndex(string? importedPath)
    {
        using var stream = Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("RulesDesk.References.json")!;
        var references = RuleReferenceStore.Read(stream);
        if (importedPath is not null && System.IO.File.Exists(importedPath))
        {
            try { references = RuleReferenceStore.Merge(references.Concat(RuleReferenceStore.ReadFile(importedPath))); }
            catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException
                or System.Text.Json.JsonException or System.IO.InvalidDataException)
            {
                ImportError = $"Imported references could not be loaded · {error.Message}";
            }
        }
        entries = references.Select(reference => (reference, reference.Aliases
            .Prepend(reference.Title).Select(Normalize).Where(phrase => phrase.Length != 0).Distinct().ToArray()))
            .Where(entry => entry.Item2.Length != 0).ToArray();
    }

    public IReadOnlyList<RuleReference> Search(string query, bool fromSpeech = false)
    {
        if (string.IsNullOrWhiteSpace(query)
            || (fromSpeech && !query.Contains('?') && !QuestionCue.IsMatch(query)))
            return [];

        string normalized = Normalize(query);
        if (normalized.Length == 0)
            return [];

        string sentence = $" {normalized} ";
        return entries.Select(entry => (entry.Reference, Score: entry.Phrases.Select(phrase =>
                normalized == phrase ? 100 + phrase.Length
                : sentence.Contains($" {phrase} ", StringComparison.Ordinal) ? 25 + phrase.Length
                : !fromSpeech && normalized.Length >= 3 && phrase.StartsWith(normalized, StringComparison.Ordinal) ? 1 : 0)
            .Max()))
            .Where(match => match.Score > 0)
            .OrderByDescending(match => match.Score)
            .Take(3)
            .Select(match => match.Reference)
            .ToArray();
    }

    private static string Normalize(string text) =>
        Punctuation.Replace(text.ToLowerInvariant(), " ").Trim();
}

internal sealed class RecentSuggestions
{
    private readonly Dictionary<string, long> shown = new(StringComparer.Ordinal);
    private readonly TimeProvider time;

    public RecentSuggestions(TimeProvider? time = null) => this.time = time ?? TimeProvider.System;

    public bool ShouldShow(Uri url)
    {
        long now = time.GetTimestamp();
        if (shown.TryGetValue(url.AbsoluteUri, out long previous)
            && time.GetElapsedTime(previous, now) < TimeSpan.FromSeconds(30))
            return false;

        shown[url.AbsoluteUri] = now;
        return true;
    }

    public void Clear() => shown.Clear();
}
