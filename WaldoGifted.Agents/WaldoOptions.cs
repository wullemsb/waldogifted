namespace WaldoGifted.Agents;

public enum ModelRoute
{
    Direct,
    Gateway
}

public enum AgentRuntime
{
    Local,
    Hosted
}

/// <summary>How the model is reached: directly via Foundry or through the standalone Azure AI Gateway.</summary>
public sealed class ModelOptions
{
    public const string SectionName = "Model";

    public ModelRoute Route { get; set; } = ModelRoute.Direct;

    /// <summary>Foundry OpenAI v1 endpoint, e.g. https://{resource}.services.ai.azure.com/openai/v1</summary>
    public string? FoundryEndpoint { get; set; }

    public string Deployment { get; set; } = "gpt-6-luna";

    /// <summary>Gateway OpenAI endpoint, e.g. https://{gateway}.ai.gateway.azure.com/default/models/openai/v1</summary>
    public string? GatewayEndpoint { get; set; }

    public string? GatewayModelAlias { get; set; }

    /// <summary>Alias with a deliberately low rate limit; used when the throttling fault is enabled.</summary>
    public string? GatewayThrottledModelAlias { get; set; }

    /// <summary>Optional gateway API key. When empty, an Entra token is used.</summary>
    public string? GatewayApiKey { get; set; }

    /// <summary>
    /// When true, the Suggestion, Budget and Quote specialists are existing prompt agents in Foundry named
    /// Foundry{Agent} (e.g. FoundryBudgetAgent) instead of in-process agents. Model and instructions come from Foundry.
    /// </summary>
    public bool UseFoundryPromptAgents { get; set; }

    /// <summary>Foundry project endpoint, e.g. https://{resource}.services.ai.azure.com/api/projects/{project}</summary>
    public string? FoundryProjectEndpoint { get; set; }

    public IReadOnlyList<string> Validate(DemoFaultOptions faults)
    {
        List<string> errors = [];
        if (UseFoundryPromptAgents && !IsAbsoluteUri(FoundryProjectEndpoint))
        {
            errors.Add("Model:FoundryProjectEndpoint must be an absolute URL when Model:UseFoundryPromptAgents is true.");
        }

        switch (Route)
        {
            case ModelRoute.Direct:
                if (!IsAbsoluteUri(FoundryEndpoint))
                {
                    errors.Add("Model:FoundryEndpoint must be an absolute URL when Model:Route is Direct.");
                }

                if (string.IsNullOrWhiteSpace(Deployment))
                {
                    errors.Add("Model:Deployment is required when Model:Route is Direct.");
                }

                if (faults.UseThrottledGatewayAlias)
                {
                    errors.Add("Faults:UseThrottledGatewayAlias requires Model:Route=Gateway.");
                }

                break;
            case ModelRoute.Gateway:
                if (!IsAbsoluteUri(GatewayEndpoint))
                {
                    errors.Add("Model:GatewayEndpoint must be an absolute URL when Model:Route is Gateway.");
                }

                if (string.IsNullOrWhiteSpace(GatewayModelAlias))
                {
                    errors.Add("Model:GatewayModelAlias is required when Model:Route is Gateway.");
                }

                if (faults.UseThrottledGatewayAlias && string.IsNullOrWhiteSpace(GatewayThrottledModelAlias))
                {
                    errors.Add("Model:GatewayThrottledModelAlias is required when Faults:UseThrottledGatewayAlias is enabled.");
                }

                break;
            default:
                errors.Add($"Unknown Model:Route '{Route}'.");
                break;
        }

        return errors;
    }

    public string ResolveModel(DemoFaultOptions faults) => Route switch
    {
        ModelRoute.Gateway when faults.UseThrottledGatewayAlias => GatewayThrottledModelAlias!,
        ModelRoute.Gateway => GatewayModelAlias!,
        _ => Deployment
    };

    private static bool IsAbsoluteUri(string? value) => Uri.TryCreate(value, UriKind.Absolute, out _);
}

/// <summary>Demo-only switches. Never surfaced in the consumer UI.</summary>
public sealed class DemoFaultOptions
{
    public const string SectionName = "Faults";

    /// <summary>Name of the specialist that should fail (EvaluatorAgent, SuggestionAgent, BudgetAgent, QuoteAgent).</summary>
    public string? FailingAgent { get; set; }

    /// <summary>Name of the specialist that should be slowed down.</summary>
    public string? SlowAgent { get; set; }

    public int SlowAgentDelayMs { get; set; } = 8000;

    /// <summary>Routes model traffic to a low-limit gateway alias so the gateway returns HTTP 429.</summary>
    public bool UseThrottledGatewayAlias { get; set; }

    public bool Fails(string agentName) =>
        string.Equals(FailingAgent, agentName, StringComparison.OrdinalIgnoreCase);

    public bool IsSlow(string agentName) =>
        string.Equals(SlowAgent, agentName, StringComparison.OrdinalIgnoreCase);

    public DemoFaultOptions Clone() => (DemoFaultOptions)MemberwiseClone();

    public void CopyFrom(DemoFaultOptions other)
    {
        FailingAgent = other.FailingAgent;
        SlowAgent = other.SlowAgent;
        SlowAgentDelayMs = other.SlowAgentDelayMs;
        UseThrottledGatewayAlias = other.UseThrottledGatewayAlias;
    }

    public bool HasSameSettings(DemoFaultOptions other) =>
        FailingAgent == other.FailingAgent &&
        SlowAgent == other.SlowAgent &&
        SlowAgentDelayMs == other.SlowAgentDelayMs &&
        UseThrottledGatewayAlias == other.UseThrottledGatewayAlias;
}
