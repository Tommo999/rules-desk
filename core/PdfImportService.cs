using System.Globalization;
using System.Text.Json;
using UglyToad.PdfPig;

namespace RulesDesk;

internal sealed record PdfScanOptions(string? Model, ModelEndpoint Endpoint, string? Pages, string? Book);
internal sealed record PageIssue(int Page, string Message);
internal sealed record ReviewTopic(string Title, string Category, string Summary, string[] Aliases, int[] Pages,
    NethysCandidate? Match, NethysCandidate[] Candidates, string? Issue)
{
    public static RuleReference CreateReference(NethysCandidate candidate, string summary, string[] aliases) =>
        new(candidate.Title, $"Archives of Nethys · {candidate.Book}", candidate.Url, summary, aliases);
}

internal sealed record PdfScanResult(string Pdf, int FirstPage, int LastPage, int PagesCompleted,
    string? Book, string Model, IReadOnlyList<PageIssue> Issues, IReadOnlyList<ReviewTopic> Topics);

internal static class PdfImportService
{
    public static (int First, int Last) GetRange(string pdf, string? pages)
    {
        using var document = PdfDocument.Open(pdf);
        return PageRange(pages, document.NumberOfPages);
    }

    public static async Task<PdfScanResult> ScanAsync(string pdf, PdfScanOptions options,
        IProgress<string>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var document = PdfDocument.Open(pdf);
        (int first, int last) = PageRange(options.Pages, document.NumberOfPages);
        using var localClient = LocalModelClient.CreateClient(options.Endpoint);
        var lm = new LocalModelClient(localClient);
        string model;
        try { model = options.Model ?? await lm.SelectModelAsync(null, token); }
        catch (HttpRequestException error)
        {
            throw new InvalidOperationException($"The model server at {options.Endpoint.Address} is unavailable. " +
                $"Start its server and check the model and API token. {error.Message}", error);
        }

        var topics = new Dictionary<(string Title, string Category), ExtractedTopic>();
        var issues = new List<PageIssue>();
        int pagesCompleted = 0;
        for (int page = first; page <= last; page++)
        {
            token.ThrowIfCancellationRequested();
            progress?.Report($"Reading PDF page {page}/{last}");
            string text = PdfRules.ReadPage(document.GetPage(page));
            if (PdfRules.Normalize(text).Length == 0)
            {
                issues.Add(new(page, "No selectable text. OCR is needed for a scanned page."));
                continue;
            }

            int discarded = 0;
            try
            {
                foreach (string chunk in PdfRules.Chunks(text))
                {
                    var result = await lm.ExtractAsync(model, chunk, token);
                    discarded += result.Discarded;
                    foreach (RuleDraft rule in result.Rules)
                    {
                        var key = (PdfRules.Normalize(rule.Title), rule.Category);
                        if (!topics.TryGetValue(key, out var topic))
                            topics[key] = topic = new(rule.Title, rule.Category, rule.Summary);
                        topic.Pages.Add(page);
                        topic.Aliases.UnionWith(rule.Aliases);
                    }
                }
                pagesCompleted++;
            }
            catch (Exception error) when (error is JsonException or InvalidDataException or KeyNotFoundException
                or InvalidOperationException)
            {
                issues.Add(new(page, $"Model output could not be read. {error.Message}"));
            }
            catch (Exception error) when (!token.IsCancellationRequested &&
                (error is HttpRequestException or OperationCanceledException))
            {
                issues.Add(new(page, $"The model server stopped at this page. {error.Message}"));
                progress?.Report($"Model request failed on page {page}. Reviewing any results so far.");
                break;
            }
            if (discarded > 0)
                issues.Add(new(page, $"Discarded {discarded} draft entries that failed source or format checks."));
        }

        using var publicClient = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(20)
        };
        publicClient.DefaultRequestHeaders.UserAgent.ParseAdd("RulesDeskImporter/1.0");
        var search = new NethysSearch(publicClient);
        var review = new List<ReviewTopic>();
        int consecutiveFailures = 0;
        foreach (var topic in topics.Values)
        {
            token.ThrowIfCancellationRequested();
            NethysMatch match;
            if (consecutiveFailures >= 3)
            {
                match = new(null, [], "Search stopped after repeated connection or service failures.");
            }
            else
            {
                try
                {
                    progress?.Report($"Searching Archives of Nethys for {topic.Title}");
                    match = await search.FindAsync(topic.Title, topic.Category, options.Book, token);
                    consecutiveFailures = 0;
                }
                catch (Exception error) when (!token.IsCancellationRequested &&
                    (error is HttpRequestException or JsonException or OperationCanceledException or InvalidOperationException or KeyNotFoundException))
                {
                    match = new(null, [], $"Archives of Nethys lookup failed. {error.Message}");
                    consecutiveFailures++;
                    if (error is InvalidOperationException && error.Message.Contains("slow down", StringComparison.Ordinal))
                        consecutiveFailures = 3;
                }
                await Task.Delay(400, token);
            }

            string[] aliases = topic.Aliases.Take(8).ToArray();
            review.Add(new(topic.Title, topic.Category, topic.Summary, aliases, topic.Pages.ToArray(),
                match.Selected, match.Candidates, match.Issue));
        }

        return new(Path.GetFileName(pdf), first, last, pagesCompleted, options.Book, model, issues, review);
    }

    private static (int First, int Last) PageRange(string? value, int pageCount)
    {
        if (value is null)
            return (1, pageCount);
        string[] parts = value.Split('-');
        if (parts.Length is 1 or 2
            && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int first)
            && int.TryParse(parts[^1], NumberStyles.None, CultureInfo.InvariantCulture, out int last)
            && first >= 1 && first <= last && last <= pageCount)
            return (first, last);
        throw new ArgumentException($"--pages expects a page or ascending range within 1–{pageCount}.");
    }

    private sealed record ExtractedTopic(string Title, string Category, string Summary)
    {
        public SortedSet<int> Pages { get; } = [];
        public HashSet<string> Aliases { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

}
