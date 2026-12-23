using System.ClientModel;
using WaldoGifted.Agents;

namespace WaldoGifted.ApiService;

public sealed record RecommendationResponse(GiftRecommendation Recommendation, string? TraceId, string Runtime, string Route);

public sealed record ErrorResponse(string Code, string Message, string? TraceId);

/// <summary>Maps backend failures to friendly, Waldo-flavoured errors. Details stay in telemetry.</summary>
public static class ErrorMapper
{
    public const int MaxMistakeLength = 1000;

    public static string? ValidateRequest(GiftRequest? request)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Mistake))
        {
            return "Tell Waldo what you did wrong first.";
        }

        if (request.Mistake.Length > MaxMistakeLength)
        {
            return $"That's quite the confession! Please keep it under {MaxMistakeLength} characters.";
        }

        if ((request.Recipient?.Length ?? 0) > 100 || (request.Relationship?.Length ?? 0) > 100)
        {
            return "Recipient and relationship must be under 100 characters.";
        }

        return null;
    }

    public static (int StatusCode, string Code, string Message) Map(Exception exception)
    {
        if (IsThrottled(exception))
        {
            return (StatusCodes.Status429TooManyRequests, "throttled",
                "The beach is too crowded right now. Waldo is queueing at the gift shop - please try again in a minute.");
        }

        if (IsAccessDenied(exception))
        {
            return (StatusCodes.Status502BadGateway, "model_access",
                "Waldo's ticket to the model was rejected at the gate. Check the model credentials and permissions.");
        }

        return exception switch
        {
            _ when Find<WaldoConfigurationException>(exception) is not null => (StatusCodes.Status500InternalServerError, "invalid_configuration",
                "Waldo's map settings don't add up. Check the Waldo configuration."),
            SpecialistFailedException s => (StatusCodes.Status502BadGateway, "agent_failed",
                $"Waldo lost one of his helpers ({s.AgentName}) in the crowd. Please try again."),
            RecommendationFormatException => (StatusCodes.Status502BadGateway, "invalid_answer",
                "Waldo came back with a crumpled map. Please try again."),
            OperationCanceledException or TimeoutException => (StatusCodes.Status504GatewayTimeout, "timeout",
                "Waldo is still searching and took too long. Please try again."),
            _ when Find<SpecialistFailedException>(exception) is { } s => (StatusCodes.Status502BadGateway, "agent_failed",
                $"Waldo lost one of his helpers ({s.AgentName}) in the crowd. Please try again."),
            _ when ContainsAgentFailure(exception) => (StatusCodes.Status502BadGateway, "agent_failed",
                "Waldo lost one of his helpers in the crowd. Please try again."),
            _ => (StatusCodes.Status500InternalServerError, "unexpected",
                "Waldo tripped over a beach towel. Please try again.")
        };
    }

    public static bool IsThrottled(Exception exception)
    {
        for (Exception? e = exception; e is not null; e = e.InnerException)
        {
            if (e is ClientResultException { Status: 429 })
            {
                return true;
            }

            if (e is HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests })
            {
                return true;
            }

            // A hosted agent wraps upstream failures in its own error message.
            if (System.Text.RegularExpressions.Regex.IsMatch(e.Message, @"\b429\b") ||
                e.Message.Contains("Too Many Requests", StringComparison.OrdinalIgnoreCase) ||
                e.Message.Contains("rate limit", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (exception is AggregateException aggregate)
        {
            return aggregate.InnerExceptions.Any(IsThrottled);
        }

        return false;
    }

    public static bool IsAccessDenied(Exception exception)
    {
        for (Exception? e = exception; e is not null; e = e.InnerException)
        {
            if (e is ClientResultException { Status: 401 or 403 } or Azure.Identity.AuthenticationFailedException
                or Azure.Identity.CredentialUnavailableException)
            {
                return true;
            }

            if (e is HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden })
            {
                return true;
            }
        }

        return exception is AggregateException aggregate && aggregate.InnerExceptions.Any(IsAccessDenied);
    }

    private static bool ContainsAgentFailure(Exception exception)
    {
        for (Exception? e = exception; e is not null; e = e.InnerException)
        {
            if (e.Message.Contains("Demo fault", StringComparison.OrdinalIgnoreCase) ||
                e.Message.Contains("lost in the crowd", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static T? Find<T>(Exception exception) where T : Exception
    {
        for (Exception? e = exception; e is not null; e = e.InnerException)
        {
            if (e is T match)
            {
                return match;
            }

            if (e is AggregateException aggregate)
            {
                foreach (Exception inner in aggregate.InnerExceptions)
                {
                    if (Find<T>(inner) is { } found)
                    {
                        return found;
                    }
                }
            }
        }

        return null;
    }
}
