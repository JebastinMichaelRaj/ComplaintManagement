using System.Text.Json;
using System.Text.Json.Serialization;
using ComplaintManagement.Web.Domain;

namespace ComplaintManagement.Web.Services.Qwen;

/// <summary>The model's answer could not be turned into a valid, in-range result.</summary>
public sealed class AiResponseException : Exception
{
    public AiResponseException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>Validated analysis. Serialised as JSON into AiSuggestions.Content.</summary>
public sealed class AnalysisResult
{
    public int CategoryId { get; set; }
    public string Category { get; set; } = "";
    public SentimentKind Sentiment { get; set; }
    public decimal SentimentScore { get; set; }
    public ComplaintPriority Priority { get; set; }
    public decimal Confidence { get; set; }
    public string Summary { get; set; } = "";
    public string Rationale { get; set; } = "";
}

public sealed class DraftResult
{
    public string Response { get; set; } = "";
    public List<string> ResolutionSteps { get; set; } = new();
    public string Rationale { get; set; } = "";
    public decimal Confidence { get; set; }
}

/// <summary>
/// Never trust model output: every field is checked against the allowed values and clamped to range.
/// Anything that does not validate becomes an AiResponseException (logged as "InvalidResponse", no suggestion created).
/// </summary>
public static class AiResponseParser
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        WriteIndented = false
    };

    public static AnalysisResult ParseAnalysis(string content, IReadOnlyList<Category> categories)
    {
        using var doc = ParseObject(content);
        var root = doc.RootElement;

        var categoryName = GetString(root, "category") ?? throw new AiResponseException("Missing 'category'.");
        var category = categories.FirstOrDefault(c => c.IsActive && string.Equals(c.Name, categoryName.Trim(), StringComparison.OrdinalIgnoreCase))
                       ?? throw new AiResponseException($"Unknown category '{Trim(categoryName, 60)}'.");

        var sentimentText = GetString(root, "sentiment") ?? throw new AiResponseException("Missing 'sentiment'.");
        if (!Enum.TryParse<SentimentKind>(sentimentText.Trim(), true, out var sentiment) || !Enum.IsDefined(sentiment))
            throw new AiResponseException($"Invalid sentiment '{Trim(sentimentText, 30)}'.");

        var priority = ParsePriority(root);
        var score = root.TryGetProperty("sentimentScore", out var s) && s.ValueKind == JsonValueKind.Number
            ? Clamp((decimal)s.GetDouble(), -1m, 1m)
            : sentiment switch { SentimentKind.Negative => -0.6m, SentimentKind.Positive => 0.6m, _ => 0m };

        return new AnalysisResult
        {
            CategoryId = category.CategoryId,
            Category = category.Name,
            Sentiment = sentiment,
            SentimentScore = Math.Round(score, 3),
            Priority = priority,
            Confidence = ReadConfidence(root),
            Summary = Trim(GetString(root, "summary") ?? "", 300),
            Rationale = Trim(GetString(root, "rationale") ?? "", 600)
        };
    }

    public static DraftResult ParseDraft(string content)
    {
        using var doc = ParseObject(content);
        var root = doc.RootElement;

        var response = GetString(root, "response")?.Trim();
        if (string.IsNullOrEmpty(response)) throw new AiResponseException("Missing 'response'.");
        if (response.Length > 3500) response = response[..3500];   // communications.Body is capped at 4000

        var steps = new List<string>();
        if (root.TryGetProperty("resolutionSteps", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var item in arr.EnumerateArray().Take(8))
                if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                    steps.Add(Trim(item.GetString()!, 300));
        if (steps.Count == 0) throw new AiResponseException("Missing 'resolutionSteps'.");

        return new DraftResult
        {
            Response = response,
            ResolutionSteps = steps,
            Rationale = Trim(GetString(root, "rationale") ?? "", 400),
            Confidence = ReadConfidence(root)
        };
    }

    /// <summary>Formats steps as the plain-text "1. ...\n2. ..." stored for a ResolutionPath suggestion.</summary>
    public static string FormatSteps(IEnumerable<string> steps)
        => string.Join("\n", steps.Select((s, i) => $"{i + 1}. {s}"));

    // ---- helpers -----------------------------------------------------------
    private static JsonDocument ParseObject(string content)
    {
        var text = (content ?? "").Trim();
        // Some models wrap JSON in ```json fences or add a sentence around it: take the outermost {...}.
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start) throw new AiResponseException("The model did not return a JSON object.");
        try
        {
            var doc = JsonDocument.Parse(text[start..(end + 1)], new JsonDocumentOptions { AllowTrailingCommas = true });
            if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new AiResponseException("The model did not return a JSON object.");
            return doc;
        }
        catch (JsonException ex)
        {
            throw new AiResponseException("The model returned malformed JSON.", ex);
        }
    }

    private static ComplaintPriority ParsePriority(JsonElement root)
    {
        if (!root.TryGetProperty("priority", out var p)) throw new AiResponseException("Missing 'priority'.");
        ComplaintPriority value;
        if (p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var n))
        {
            if (n is < 1 or > 4) throw new AiResponseException($"Priority {n} is out of range.");
            value = (ComplaintPriority)n;
        }
        else if (p.ValueKind == JsonValueKind.String && Enum.TryParse(p.GetString()?.Trim(), true, out value) && Enum.IsDefined(value)) { }
        else throw new AiResponseException("Invalid 'priority'.");
        return value;
    }

    private static decimal ReadConfidence(JsonElement root)
        => root.TryGetProperty("confidence", out var c) && c.ValueKind == JsonValueKind.Number
            ? Math.Round(Clamp((decimal)c.GetDouble(), 0m, 1m), 3) : 0.5m;

    private static string? GetString(JsonElement root, string name)
        => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static decimal Clamp(decimal v, decimal min, decimal max) => v < min ? min : v > max ? max : v;
    private static string Trim(string s, int max) => s.Length <= max ? s : s[..max];
}
