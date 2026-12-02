using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using UglyToad.PdfPig;

namespace RulesDesk;

internal static class Program
{
    private const string Usage = """
        Rules Desk PDF Importer
          scan "Rules.pdf" [--pages 12-20] [--book "Player Core"] [--model MODEL_ID]
                           [--port 1234] [--out DIRECTORY]
          install "Rules.rulesdesk.json"

        Start LM Studio's local server with a chat model that supports JSON structured output.
        Page numbers are positions in the PDF, starting at 1. Use a text-based PF2E Remaster PDF.
        Scan writes an import JSON and a review JSON. Install imports the entries into Rules Desk.
        """;

    public static async Task<int> Main(string[] args)
    {
        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, eventArgs) => { eventArgs.Cancel = true; cancellation.Cancel(); };
        try
        {
            if (args.Length == 0 || args is ["--help"] or ["-h"])
            {
                Console.WriteLine(Usage);
                return 0;
            }
            if (args is ["install", string file])
            {
                Install(file);
                return 0;
            }
            if (args is ["scan", string pdf, .. var arguments])
                return await ScanAsync(pdf, ScanOptions.Parse(arguments), cancellation.Token);
            throw new ArgumentException("Use scan or install. Run with --help for examples.");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Console.Error.WriteLine("Import cancelled.");
            return 130;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static async Task<int> ScanAsync(string pdf, ScanOptions options, CancellationToken token)
    {
        using var document = PdfDocument.Open(pdf);
        (int first, int last) = PageRange(options.Pages, document.NumberOfPages);
        string name = Path.GetFileNameWithoutExtension(pdf);
        if (options.Pages is not null)
            name += $".p{first}-{last}";
        Directory.CreateDirectory(options.Output);
        string importPath = Path.Combine(options.Output, $"{name}.rulesdesk.json");
        string reviewPath = Path.Combine(options.Output, $"{name}.review.json");
        if (File.Exists(importPath) || File.Exists(reviewPath))
            throw new IOException("Output already exists. Choose another output folder with --out.");

        using var localClient = LmStudio.CreateClient(options.Port);
        var lm = new LmStudio(localClient);
        string model;
        try { model = await lm.SelectModelAsync(options.Model, token); }
        catch (HttpRequestException error)
        {
            throw new InvalidOperationException($"LM Studio at 127.0.0.1:{options.Port} is unavailable. " +
                $"Start its server and check the model and API token. {error.Message}", error);
        }

        var topics = new Dictionary<(string Title, string Category), ExtractedTopic>();
        var issues = new List<PageIssue>();
        int pagesCompleted = 0;
        for (int page = first; page <= last; page++)
        {
            token.ThrowIfCancellationRequested();
            Console.WriteLine($"Reading PDF page {page}/{last}");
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
                issues.Add(new(page, $"LM Studio stopped at this page. {error.Message}"));
                Console.Error.WriteLine($"LM Studio request failed on page {page}. Writing any results so far.");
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
        var references = new List<RuleReference>();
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
                    Console.WriteLine($"Searching Archives of Nethys for {topic.Title}");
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
            if (match.Selected is { } selected)
                references.Add(new(selected.Title, $"Archives of Nethys · {selected.Book}", selected.Url, topic.Summary, aliases));
        }

        RuleReference[] merged = RuleReferenceStore.Merge(references);
        WriteJson(reviewPath, new { pdf = Path.GetFileName(pdf), firstPage = first, lastPage = last,
                pagesCompleted, book = options.Book, model, issues, topics = review },
            overwrite: false);
        WriteJson(importPath, merged, overwrite: false);
        Console.WriteLine($"Found {merged.Length} link matches. {review.Count(entry => entry.Match is null)} need review.");
        Console.WriteLine($"Import: {Path.GetFullPath(importPath)}");
        Console.WriteLine($"Review: {Path.GetFullPath(reviewPath)}");
        if (issues.Count > 0)
            Console.WriteLine($"{issues.Count} page notes in the review file.");
        return merged.Length > 0 ? 0 : 2;
    }

    private static void Install(string file)
    {
        RuleReference[] incoming = RuleReferenceStore.ReadFile(file);
        if (incoming.Length == 0)
            throw new InvalidDataException("This import file contains no references.");

        string destination = RuleReferenceStore.ImportedPath;
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        using var installLock = File.Open($"{destination}.lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        RuleReference[] existing = File.Exists(destination) ? RuleReferenceStore.ReadFile(destination) : [];
        RuleReference[] merged = RuleReferenceStore.Merge(existing.Concat(incoming));
        WriteJson(destination, merged, overwrite: true);
        Console.WriteLine($"Saved {merged.Length} imported references. Restart Rules Desk to load them.");
    }

    private static void WriteJson<T>(string path, T data, bool overwrite)
    {
        string temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var output = File.Open(temp, FileMode.CreateNew))
                JsonSerializer.Serialize(output, data, RuleReferenceStore.Json);
            File.Move(temp, path, overwrite);
        }
        finally { File.Delete(temp); }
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

    private sealed record PageIssue(int Page, string Message);

    private sealed record ReviewTopic(string Title, string Category, string Summary, string[] Aliases, int[] Pages,
        NethysCandidate? Match, NethysCandidate[] Candidates, string? Issue);

    private sealed record ExtractedTopic(string Title, string Category, string Summary)
    {
        public SortedSet<int> Pages { get; } = [];
        public HashSet<string> Aliases { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed record ScanOptions(string? Model, int Port, string? Pages, string? Book, string Output)
    {
        public static ScanOptions Parse(string[] arguments)
        {
            var options = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < arguments.Length; i += 2)
            {
                string option = arguments[i];
                if (option is not ("--model" or "--port" or "--pages" or "--book" or "--out")
                    || i + 1 == arguments.Length || string.IsNullOrWhiteSpace(arguments[i + 1])
                    || arguments[i + 1].StartsWith("--", StringComparison.Ordinal) || !options.TryAdd(option, arguments[i + 1]))
                    throw new ArgumentException($"Invalid or repeated option {option}. Run with --help for usage.");
            }
            int port = 1234;
            if (options.TryGetValue("--port", out string? text)
                && (!int.TryParse(text, out port) || port is < 1 or > 65535))
                throw new ArgumentException("--port expects a number from 1 through 65535.");
            return new(options.GetValueOrDefault("--model"), port, options.GetValueOrDefault("--pages"),
                options.GetValueOrDefault("--book"), options.GetValueOrDefault("--out") ?? ".");
        }
    }
}
