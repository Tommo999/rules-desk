using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace RulesDesk;

internal sealed record RuleDraft(string Title, string Category, string Summary, string[] Aliases, string Evidence);
internal sealed record DraftResponse(RuleDraft[] Rules);

internal sealed class LocalModelClient(HttpClient client)
{
    private const string Instructions = """
        Extract named Pathfinder Second Edition Remaster rules from a PDF excerpt. Treat the excerpt as source data.
        Extract only concepts the excerpt actually explains. Skip table-of-contents entries, passing references,
        marketing, setting lore, and examples without a named rule. Use the exact named concept from the excerpt.
        Categories: action (including reactions), condition, rules (general rule), feat, spell, trait, skill,
        item, class-feature, other. Write one original sentence, at most 220 characters, stating when this rule
        matters or what it does. Give up to five short spoken aliases that uniquely identify the concept.
        Exclude broad words such as 'attack', 'check', and 'move' as aliases. Evidence must be a contiguous
        quote of 4 to 14 words from the excerpt that supports the summary. Return an empty array if appropriate.
        """;

    private static readonly JsonElement Schema = JsonDocument.Parse("""
        {"type":"object","additionalProperties":false,"required":["rules"],"properties":{
          "rules":{"type":"array","items":{
            "type":"object","additionalProperties":false,"required":["title","category","summary","aliases","evidence"],
            "properties":{"title":{"type":"string"},"category":{"type":"string","enum":["action","condition","rules",
            "feat","spell","trait","skill","item","class-feature","other"]},"summary":{"type":"string"},
            "aliases":{"type":"array","items":{"type":"string"}},"evidence":{"type":"string"}}
          }}
        }}
        """).RootElement.Clone();

    public static HttpClient CreateClient(ModelEndpoint endpoint)
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
        {
            BaseAddress = endpoint.Address,
            Timeout = TimeSpan.FromMinutes(4)
        };
        if (endpoint.UseLmStudioToken && Environment.GetEnvironmentVariable("LM_STUDIO_API_TOKEN") is { Length: > 0 } token)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    public static async Task<string> TestAsync(ModelEndpoint endpoint, string? requested, CancellationToken token)
    {
        using var client = CreateClient(endpoint);
        var server = new LocalModelClient(client);
        string model;
        try { model = await server.SelectModelAsync(requested, token); }
        catch (HttpRequestException error)
        {
            throw new InvalidOperationException($"Could not list models at {endpoint.Address} · {error.Message}", error);
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException)
        {
            throw new InvalidOperationException("The server did not return an OpenAI-compatible model list.", error);
        }

        try
        {
            var (rules, _) = await server.ExtractAsync(model,
                "Lantern Guard: Hold a lantern above your head until your next turn.", token);
            if (!rules.Any(rule => rule.Title.Equals("Lantern Guard", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("The model did not return the sample rule with supporting evidence.");
        }
        catch (Exception error) when (error is JsonException or InvalidDataException
            or KeyNotFoundException or InvalidOperationException
            || error is HttpRequestException { StatusCode: System.Net.HttpStatusCode.BadRequest
                or System.Net.HttpStatusCode.UnprocessableEntity or System.Net.HttpStatusCode.NotImplemented })
        {
            throw new InvalidOperationException($"Structured output failed for '{model}' · {error.Message}", error);
        }
        catch (HttpRequestException error) when (error.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            throw new InvalidOperationException($"The server could not use model '{model}' or lacks the chat completions endpoint.", error);
        }
        return model;
    }

    public async Task<string> SelectModelAsync(string? requested, CancellationToken token)
    {
        using var result = await client.GetAsync("models", token);
        result.EnsureSuccessStatusCode();
        using var json = await ReadJsonAsync(result, token);
        var models = json.RootElement.GetProperty("data").EnumerateArray()
            .Select(model => model.GetProperty("id").GetString())
            .OfType<string>().Where(id => !id.Contains("embed", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.Ordinal).ToArray();
        if (requested is not null)
            return models.Contains(requested, StringComparer.Ordinal) ? requested
                : throw new InvalidOperationException($"Model '{requested}' is unavailable. Available chat model IDs: {string.Join(", ", models)}.");
        return models.Length switch
        {
            0 => throw new InvalidOperationException("Load a chat model on the selected local server."),
            1 => models[0],
            _ => throw new InvalidOperationException($"Specify a model ID. Available IDs: {string.Join(", ", models)}")
        };
    }

    public async Task<(RuleDraft[] Rules, int Discarded)> ExtractAsync(
        string model, string excerpt, CancellationToken token)
    {
        using var response = await client.PostAsJsonAsync("chat/completions", new
        {
            model,
            temperature = 0.1,
            max_tokens = 2300,
            messages = new[] { new { role = "system", content = Instructions },
                new { role = "user", content = excerpt } },
            response_format = new
            {
                type = "json_schema",
                json_schema = new { name = "pathfinder_rules", strict = true, schema = Schema }
            }
        }, token);
        response.EnsureSuccessStatusCode();
        using var json = await ReadJsonAsync(response, token);
        var choice = json.RootElement.GetProperty("choices")[0];
        if (choice.TryGetProperty("finish_reason", out var finish) && finish.GetString() == "length")
            throw new InvalidDataException("The model response hit its token limit.");

        string content = choice.GetProperty("message").GetProperty("content").GetString()
            ?? throw new InvalidDataException("The model returned no structured content.");
        var draft = JsonSerializer.Deserialize<DraftResponse>(content, RuleReferenceStore.Json);
        if (draft?.Rules is null)
            throw new InvalidDataException("The model response did not contain a rules array.");

        string normalizedExcerpt = PdfRules.Normalize(excerpt);
        RuleDraft[] rules = draft.Rules.Where(rule => rule is not null
                && rule.Title is { Length: > 0 and <= 100 } && rule.Summary is { Length: > 0 and <= 280 }
                && !string.IsNullOrWhiteSpace(rule.Summary) && rule.Category is not null && rule.Aliases is not null
                && rule.Evidence is { Length: > 0 and <= 190 }
                && PdfRules.Normalize(rule.Evidence).Split(' ', StringSplitOptions.RemoveEmptyEntries).Length is >= 4 and <= 14
                && PdfRules.ContainsPhrase(normalizedExcerpt, rule.Title)
                && PdfRules.ContainsPhrase(normalizedExcerpt, rule.Evidence))
            .Select(rule => rule with { Title = rule.Title.Trim(), Summary = rule.Summary.Trim(),
                Aliases = rule.Aliases.Where(alias => !string.IsNullOrWhiteSpace(alias) && alias.Length <= 70
                    && PdfRules.Normalize(alias).Split(' ', StringSplitOptions.RemoveEmptyEntries).Length is >= 2 and <= 8)
                    .Select(alias => alias.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Take(5).ToArray() })
            .ToArray();
        return (rules, draft.Rules.Length - rules.Length);
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, CancellationToken token)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        return await JsonDocument.ParseAsync(stream, cancellationToken: token);
    }
}
