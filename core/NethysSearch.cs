using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RulesDesk;

internal sealed record NethysCandidate(string Title, string Book, string Category, Uri Url, bool Remaster);
internal sealed record NethysMatch(NethysCandidate? Selected, NethysCandidate[] Candidates, string? Issue);

internal sealed partial class NethysSearch(HttpClient client)
{
    private static readonly Uri Site = new("https://2e.aonprd.com/");
    private static readonly Uri Search = new("https://elasticsearch.aonprd.com/aon/_search");

    public async Task<NethysMatch> FindAsync(string title, string category, string? book, CancellationToken token)
    {
        // Query only the public rule name. The PDF excerpt and model output stay on the PC.
        string query = Uri.EscapeDataString($"name:\"{PdfRules.Normalize(title)}\"");
        string url = $"{Search}?q={query}&size=30" +
            "&_source=name,url,primary_source,category,legacy_id,remaster_id,exclude_from_search,release_date";
        using var response = await client.GetAsync(url, token);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            throw new InvalidOperationException("Archives of Nethys asked the importer to slow down. Try the remaining pages later.");
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var data = await JsonDocument.ParseAsync(stream, cancellationToken: token);
        if (data.RootElement.TryGetProperty("timed_out", out var timedOut) && timedOut.ValueKind == JsonValueKind.True)
            throw new InvalidOperationException("Archives of Nethys returned a partial search.");

        var candidates = data.RootElement.GetProperty("hits").GetProperty("hits").EnumerateArray()
            .Select(hit => hit.GetProperty("_source")).Select(ReadCandidate).OfType<NethysCandidate>()
            .Where(candidate => PdfRules.Normalize(candidate.Title) == PdfRules.Normalize(title)).ToArray();
        return Choose(candidates, category, book);
    }

    internal static NethysMatch Choose(NethysCandidate[] candidates, string category, string? book)
    {
        var matches = candidates.Where(candidate => candidate.Remaster
                && (category == "other" || candidate.Category == category)
                && (book is null || candidate.Book.Equals(book, StringComparison.OrdinalIgnoreCase)))
            .DistinctBy(candidate => candidate.Url.AbsoluteUri, StringComparer.Ordinal).ToArray();
        return matches.Length switch
        {
            1 => new(matches[0], [], null),
            0 => new(null, candidates, "No exact Remaster match for this name, category, and optional book."),
            _ => new(null, matches, "Multiple exact Remaster matches. Choose the relevant link during review.")
        };
    }

    private static NethysCandidate? ReadCandidate(JsonElement source)
    {
        string? title = GetString(source, "name");
        string? book = GetString(source, "primary_source");
        string? category = GetString(source, "category");
        string? path = GetString(source, "url");
        if (title is null || book is null || category is null || path is null || !DirectPath().IsMatch(path)
            || (source.TryGetProperty("exclude_from_search", out var hide) && hide.ValueKind == JsonValueKind.True))
            return null;

        bool remaster = !HasLinks(source, "remaster_id") && (HasLinks(source, "legacy_id")
            || book == "Rage of Elements" || (DateOnly.TryParseExact(GetString(source, "release_date"), "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date)
                && date >= new DateOnly(2023, 11, 15)));
        return new(title, book, category, new Uri(Site, path), remaster);
    }

    private static bool HasLinks(JsonElement source, string property) =>
        source.TryGetProperty(property, out var links) && links.ValueKind == JsonValueKind.Array && links.GetArrayLength() > 0;

    private static string? GetString(JsonElement source, string property) =>
        source.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    [GeneratedRegex(@"^/[A-Za-z]+\.aspx\?ID=[0-9]+(?:#[A-Za-z0-9_%-]+)?$")]
    private static partial Regex DirectPath();
}
