using System.Net;
using System.Net.Http.Json;

namespace WaldoGifted.Web;

public sealed record GiftRequest(string Mistake, string? Recipient, string? Relationship);

public sealed record SeverityAssessment(int Score, string Label, string Rationale);

public sealed record CostEstimate(decimal Min, decimal Max, string Currency);

public sealed record GiftRecommendation(
    string Title,
    string Description,
    SeverityAssessment Severity,
    CostEstimate EstimatedCost,
    string Quote,
    string FunnyExplanation);

public sealed record RecommendationResponse(GiftRecommendation Recommendation, string? TraceId, string Runtime, string Route);

public sealed record ErrorResponse(string Code, string Message, string? TraceId);

/// <summary>Either a recommendation or a friendly error; the UI never sees raw exceptions.</summary>
public sealed record WaldoResult(RecommendationResponse? Success, ErrorResponse? Error);

public sealed class WaldoApiClient(HttpClient httpClient, ILogger<WaldoApiClient> logger)
{
    public async Task<WaldoResult> FindGiftAsync(GiftRequest request, CancellationToken cancellationToken = default)
    {
        try
        {
            using HttpResponseMessage response = await httpClient.PostAsJsonAsync("/api/recommendations", request, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadFromJsonAsync<RecommendationResponse>(cancellationToken);
                return body is null
                    ? new WaldoResult(null, new ErrorResponse("invalid_answer", "Waldo came back empty-handed. Try again?", null))
                    : new WaldoResult(body, null);
            }

            ErrorResponse? error = null;
            try
            {
                error = await response.Content.ReadFromJsonAsync<ErrorResponse>(cancellationToken);
            }
            catch (System.Text.Json.JsonException)
            {
                // Non-JSON error body (for example a proxy page); fall through to the generic message.
            }

            return new WaldoResult(null, error ?? new ErrorResponse(
                response.StatusCode == HttpStatusCode.TooManyRequests ? "throttled" : "unexpected",
                "Waldo tripped over his walking stick. Please try again.",
                null));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogError(ex, "Calling the WaldoGifted API failed");
            return new WaldoResult(null, new ErrorResponse(
                ex is TaskCanceledException ? "timeout" : "unavailable",
                ex is TaskCanceledException
                    ? "Waldo searched so long he got lost in the crowd. Please try again."
                    : "Waldo's headquarters can't be reached right now. Please try again in a moment.",
                System.Diagnostics.Activity.Current?.TraceId.ToString()));
        }
    }
}
