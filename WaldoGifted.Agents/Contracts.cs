using System.Text.Json;
using System.Text.Json.Serialization;

namespace WaldoGifted.Agents;

public sealed record GiftRequest(string Mistake, string? Recipient = null, string? Relationship = null);

public sealed record SeverityAssessment(int Score, string Label, string Rationale);

public sealed record CostEstimate(decimal Min, decimal Max, string Currency);

public sealed record GiftRecommendation(
    string Title,
    string Description,
    SeverityAssessment Severity,
    CostEstimate EstimatedCost,
    string Quote,
    string FunnyExplanation);

public sealed class RecommendationFormatException(string message) : Exception(message);

public static class RecommendationParser
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

    /// <summary>Parses and validates the coordinator's final JSON answer.</summary>
    public static GiftRecommendation Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new RecommendationFormatException("Waldo returned an empty answer.");
        }

        string json = ExtractJson(text);
        GiftRecommendation? recommendation;
        try
        {
            recommendation = JsonSerializer.Deserialize<GiftRecommendation>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new RecommendationFormatException($"Waldo's answer is not valid JSON: {ex.Message}");
        }

        if (recommendation is null)
        {
            throw new RecommendationFormatException("Waldo's answer is empty JSON.");
        }

        Validate(recommendation);
        return recommendation;
    }

    public static void Validate(GiftRecommendation r)
    {
        List<string> errors = [];
        if (string.IsNullOrWhiteSpace(r.Title)) errors.Add("title is missing");
        if (string.IsNullOrWhiteSpace(r.Description)) errors.Add("description is missing");
        if (string.IsNullOrWhiteSpace(r.Quote)) errors.Add("quote is missing");
        if (string.IsNullOrWhiteSpace(r.FunnyExplanation)) errors.Add("funnyExplanation is missing");
        if (r.Severity is null) errors.Add("severity is missing");
        else if (r.Severity.Score is < 1 or > 10) errors.Add("severity.score must be between 1 and 10");
        if (r.EstimatedCost is null) errors.Add("estimatedCost is missing");
        else
        {
            if (r.EstimatedCost.Min < 0 || r.EstimatedCost.Max < r.EstimatedCost.Min)
                errors.Add("estimatedCost range is invalid");
            if (string.IsNullOrWhiteSpace(r.EstimatedCost.Currency)) errors.Add("estimatedCost.currency is missing");
        }

        if (errors.Count > 0)
        {
            throw new RecommendationFormatException("Waldo's answer is incomplete: " + string.Join("; ", errors) + ".");
        }
    }

    private static string ExtractJson(string text)
    {
        int start = text.IndexOf('{');
        int end = text.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            throw new RecommendationFormatException("Waldo's answer does not contain a JSON object.");
        }

        return text[start..(end + 1)];
    }
}
