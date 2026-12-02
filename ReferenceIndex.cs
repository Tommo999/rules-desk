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

    private readonly (RuleReference Reference, (string Original, string Normalized)[] Phrases)[] entries;
    public string? ImportError { get; }

    public ReferenceIndex() : this(RuleReferenceStore.ImportedPath, AliasOverrides.Path) { }

    internal ReferenceIndex(string? importedPath, string? aliasPath = null)
    {
        using var stream = Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("RulesDesk.References.json")!;
        var references = RuleReferenceStore.Read(stream, requireSummary: false);
        if (importedPath is not null && System.IO.File.Exists(importedPath))
        {
            try { references = RuleReferenceStore.Merge(references.Concat(RuleReferenceStore.ReadFile(importedPath))); }
            catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException
                or System.Text.Json.JsonException or System.IO.InvalidDataException)
            {
                ImportError = $"Imported references could not be loaded · {error.Message}";
            }
        }
        if (aliasPath is not null)
        {
            try
            {
                var overrides = AliasOverrides.Read(aliasPath);
                references = references.Select(reference => overrides.TryGetValue(reference.Url.AbsoluteUri, out var aliases)
                    ? reference with { Aliases = aliases } : reference).ToArray();
            }
            catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException
                or System.Text.Json.JsonException or System.IO.InvalidDataException)
            {
                ImportError = $"Saved aliases could not be loaded · {error.Message}";
            }
        }
        entries = references.Select(reference => (reference, reference.Aliases.Prepend(reference.Title)
            .Select(phrase => (Original: phrase, Normalized: Normalize(phrase)))
            .Where(phrase => phrase.Normalized.Length != 0).DistinctBy(phrase => phrase.Normalized).ToArray()))
            .Where(entry => entry.Item2.Length != 0).ToArray();
    }

    public IReadOnlyList<RuleReference> Search(string query, bool fromSpeech = false) =>
        Find(query, fromSpeech).Select(match => match.Reference).ToArray();

    public IReadOnlyList<ReferenceMatch> Find(string query, bool fromSpeech = false, Func<Uri, bool>? allow = null)
    {
        if (string.IsNullOrWhiteSpace(query)
            || (fromSpeech && !query.Contains('?') && !QuestionCue.IsMatch(query)))
            return [];

        string normalized = Normalize(query);
        if (normalized.Length == 0)
            return [];

        string sentence = $" {normalized} ";
        return entries.Where(entry => allow is null || allow(entry.Reference.Url))
            .Select(entry => (entry.Reference, Best: entry.Phrases.Select(phrase => (phrase.Original, Score:
                normalized == phrase.Normalized ? 100 + phrase.Normalized.Length
                : sentence.Contains($" {phrase.Normalized} ", StringComparison.Ordinal) ? 25 + phrase.Normalized.Length
                : !fromSpeech && normalized.Length >= 3 && phrase.Normalized.StartsWith(normalized, StringComparison.Ordinal) ? 1 : 0))
                .MaxBy(match => match.Score)))
            .Where(match => match.Best.Score > 0)
            .OrderByDescending(match => match.Best.Score)
            .Take(3)
            .Select(match => new ReferenceMatch(match.Reference, match.Best.Original))
            .ToArray();
    }

    private static string Normalize(string text) =>
        Punctuation.Replace(text.ToLowerInvariant(), " ").Trim();
}

internal sealed record ReferenceMatch(RuleReference Reference, string Phrase);

internal sealed class RecentSuggestions
{
    private readonly Dictionary<string, long> shown = new(StringComparer.Ordinal);
    private readonly HashSet<string> dismissed = new(StringComparer.Ordinal);
    private readonly TimeProvider time;

    public RecentSuggestions(TimeProvider? time = null) => this.time = time ?? TimeProvider.System;

    public bool ShouldShow(Uri url)
    {
        if (!CanSuggest(url))
            return false;
        long now = time.GetTimestamp();
        if (shown.TryGetValue(url.AbsoluteUri, out long previous)
            && time.GetElapsedTime(previous, now) < TimeSpan.FromSeconds(30))
            return false;

        shown[url.AbsoluteUri] = now;
        return true;
    }

    public bool CanSuggest(Uri url) => !dismissed.Contains(url.AbsoluteUri);
    public void Dismiss(Uri url) => dismissed.Add(url.AbsoluteUri);
    public void ForgetShown(Uri url) => shown.Remove(url.AbsoluteUri);

    public void Clear()
    {
        shown.Clear();
        dismissed.Clear();
    }
}
