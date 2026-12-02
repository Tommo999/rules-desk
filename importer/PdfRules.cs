using System.Text.RegularExpressions;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.DocumentLayoutAnalysis.PageSegmenter;
using UglyToad.PdfPig.DocumentLayoutAnalysis.ReadingOrderDetector;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor;

namespace RulesDesk;

internal static partial class PdfRules
{
    public static string ReadPage(Page page)
    {
        var words = NearestNeighbourWordExtractor.Instance.GetWords(page.Letters);
        var blocks = DocstrumBoundingBoxes.Instance.GetBlocks(words);
        string text = string.Join("\n\n", UnsupervisedReadingOrderDetector.Instance.Get(blocks)
            .Select(block => block.Text));
        if (string.IsNullOrWhiteSpace(text))
            text = ContentOrderTextExtractor.GetText(page);
        return text;
    }

    public static IEnumerable<string> Chunks(string text)
    {
        const int maximum = 3500;
        const int overlap = 350;
        int position = 0;
        while (position < text.Length)
        {
            int length = Math.Min(maximum, text.Length - position);
            if (length == maximum)
            {
                int boundary = text.LastIndexOf('\n', position + maximum - 1, maximum - 2300);
                if (boundary >= position)
                    length = boundary - position + 1;
            }
            yield return text.Substring(position, length);
            if (position + length == text.Length)
                yield break;
            position += length - overlap;
        }
    }

    public static string Normalize(string value) =>
        NonWord().Replace(value.Normalize(System.Text.NormalizationForm.FormKC).ToLowerInvariant(), " ").Trim();

    public static bool ContainsPhrase(string normalizedText, string phrase)
    {
        string normalized = Normalize(phrase);
        return normalized.Length != 0 && $" {normalizedText} ".Contains($" {normalized} ", StringComparison.Ordinal);
    }

    [GeneratedRegex(@"[^\p{L}\p{Nd}]+")]
    private static partial Regex NonWord();
}
