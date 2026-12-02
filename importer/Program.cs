namespace RulesDesk;

internal static class Program
{
    private const string Usage = """
        Rules Desk PDF Importer
          scan "Rules.pdf" [--pages 12-20] [--book "Player Core"] [--model MODEL_ID]
                           [--server lm-studio|ollama|custom] [--endpoint URL] [--port PORT] [--out DIRECTORY]
          test [--server lm-studio|ollama|custom] [--endpoint URL] [--port PORT] [--model MODEL_ID]
          install "Rules.rulesdesk.json"

        Start a local OpenAI-compatible server with a chat model that supports JSON structured output.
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
            if (args is ["test", .. var testArguments])
            {
                var options = ScanOptions.Parse(testArguments, test: true);
                string model = await LocalModelClient.TestAsync(options.Endpoint, options.Model, cancellation.Token);
                Console.WriteLine($"Structured output verified with {model}.");
                return 0;
            }
            throw new ArgumentException("Use scan, test, or install. Run with --help for examples.");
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
        var (first, last) = PdfImportService.GetRange(pdf, options.Pages);
        string name = Path.GetFileNameWithoutExtension(pdf);
        if (options.Pages is not null)
            name += $".p{first}-{last}";
        Directory.CreateDirectory(options.Output);
        string importPath = Path.Combine(options.Output, $"{name}.rulesdesk.json");
        string reviewPath = Path.Combine(options.Output, $"{name}.review.json");
        if (File.Exists(importPath) || File.Exists(reviewPath))
            throw new IOException("Output already exists. Choose another output folder with --out.");

        var scanOptions = new PdfScanOptions(options.Model, options.Endpoint, options.Pages, options.Book);
        var result = await PdfImportService.ScanAsync(pdf, scanOptions, new ConsoleProgress(), token);
        RuleReference[] references = RuleReferenceStore.Merge(result.Topics.Where(topic => topic.Match is not null)
            .Select(topic => ReviewTopic.CreateReference(topic.Match!, topic.Summary, topic.Aliases)));
        RuleReferenceStore.WriteJson(reviewPath, result, overwrite: false);
        RuleReferenceStore.WriteJson(importPath, references, overwrite: false);
        Console.WriteLine($"Found {references.Length} link matches. {result.Topics.Count(entry => entry.Match is null)} need review.");
        Console.WriteLine($"Import: {Path.GetFullPath(importPath)}");
        Console.WriteLine($"Review: {Path.GetFullPath(reviewPath)}");
        if (result.Issues.Count > 0)
            Console.WriteLine($"{result.Issues.Count} page notes in the review file.");
        return references.Length > 0 ? 0 : 2;
    }

    private static void Install(string file)
    {
        int count = RuleReferenceStore.Install(RuleReferenceStore.ReadFile(file));
        Console.WriteLine($"Saved {count} imported references. Restart Rules Desk to load them.");
    }

    private sealed class ConsoleProgress : IProgress<string>
    {
        public void Report(string value) => Console.WriteLine(value);
    }

    private sealed record ScanOptions(string? Model, ModelEndpoint Endpoint, string? Pages, string? Book, string Output)
    {
        public static ScanOptions Parse(string[] arguments, bool test = false)
        {
            var options = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < arguments.Length; i += 2)
            {
                string option = arguments[i];
                if (option is not ("--model" or "--port" or "--pages" or "--book" or "--out" or "--server" or "--endpoint")
                    || (test && option is ("--pages" or "--book" or "--out"))
                    || i + 1 == arguments.Length || string.IsNullOrWhiteSpace(arguments[i + 1])
                    || arguments[i + 1].StartsWith("--", StringComparison.Ordinal) || !options.TryAdd(option, arguments[i + 1]))
                    throw new ArgumentException($"Invalid or repeated option {option}. Run with --help for usage.");
            }
            int? port = null;
            if (options.TryGetValue("--port", out string? text))
            {
                if (!int.TryParse(text, out int value) || value is < 1 or > 65535)
                    throw new ArgumentException("--port expects a number from 1 through 65535.");
                port = value;
            }
            var preset = ModelServer.Find(options.GetValueOrDefault("--server") ?? "lm-studio");
            var endpoint = preset.Connect(options.GetValueOrDefault("--endpoint"), port);
            return new(options.GetValueOrDefault("--model"), endpoint, options.GetValueOrDefault("--pages"),
                options.GetValueOrDefault("--book"), options.GetValueOrDefault("--out") ?? ".");
        }
    }
}
