using System.ClientModel;
using System.ClientModel.Primitives;
using System.Diagnostics;
using Azure.Identity;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using OpenAI.Responses;
using WaldoGifted.Agents;

namespace WaldoGifted.ApiService;

public sealed class AgentOptions
{
    public const string SectionName = "Agent";

    public AgentRuntime Runtime { get; set; } = AgentRuntime.Local;

    /// <summary>
    /// Foundry hosted agent invocation base URL, e.g.
    /// https://{resource}.services.ai.azure.com/api/projects/{project}/agents/{name}/endpoint/protocols/openai.
    /// When empty, the Aspire-orchestrated hosted agent (service "hostedagent") is used.
    /// </summary>
    public string? HostedEndpoint { get; set; }
}

public interface IGiftRecommender
{
    Task<GiftRecommendation> RecommendAsync(GiftRequest request, CancellationToken cancellationToken);
}

/// <summary>Picks the Local or Hosted runtime from the current (reloadable) settings on every request.</summary>
public sealed class RuntimeGiftRecommender(
    IOptionsMonitor<AgentOptions> agentOptions,
    GiftTeamProvider giftTeam,
    IConfiguration configuration,
    ILoggerFactory loggerFactory) : IGiftRecommender
{
    private readonly Lock _lock = new();
    private (string? Endpoint, HostedGiftRecommender Recommender)? _hosted;

    public AgentRuntime CurrentRuntime => agentOptions.CurrentValue.Runtime;

    /// <summary>Route used by the in-process team; in hosted mode the hosted agent owns its route.</summary>
    public ModelRoute CurrentRoute => giftTeam.CurrentModelOptions.Route;

    public Task<GiftRecommendation> RecommendAsync(GiftRequest request, CancellationToken cancellationToken)
    {
        AgentOptions options = agentOptions.CurrentValue;
        IGiftRecommender recommender = options.Runtime == AgentRuntime.Hosted
            ? GetHosted(options)
            : new LocalGiftRecommender(giftTeam.GetCoordinator());
        return recommender.RecommendAsync(request, cancellationToken);
    }

    private HostedGiftRecommender GetHosted(AgentOptions options)
    {
        lock (_lock)
        {
            if (_hosted is not { } hosted || hosted.Endpoint != options.HostedEndpoint)
            {
                hosted = (options.HostedEndpoint, new HostedGiftRecommender(
                    HostedGiftRecommender.CreateClient(options, configuration, loggerFactory)));
                _hosted = hosted;
            }

            return hosted.Recommender;
        }
    }
}

/// <summary>Runs the MAF coordinator and its specialists in-process.</summary>
public sealed class LocalGiftRecommender(AIAgent coordinator) : IGiftRecommender
{
    public async Task<GiftRecommendation> RecommendAsync(GiftRequest request, CancellationToken cancellationToken)
    {
        AgentResponse response = await coordinator.RunAsync(GiftTeam.BuildPrompt(request), cancellationToken: cancellationToken);
        return RecommendationParser.Parse(response.ToString());
    }
}

/// <summary>Calls the coordinator running as a Foundry hosted agent over the OpenAI Responses protocol.</summary>
public sealed class HostedGiftRecommender(IChatClient hostedAgent) : IGiftRecommender
{
    public async Task<GiftRecommendation> RecommendAsync(GiftRequest request, CancellationToken cancellationToken)
    {
        ChatResponse response = await hostedAgent.GetResponseAsync(GiftTeam.BuildPrompt(request), cancellationToken: cancellationToken);
        return RecommendationParser.Parse(response.Text);
    }

#pragma warning disable OPENAI001
    public static IChatClient CreateClient(AgentOptions options, IConfiguration configuration, ILoggerFactory loggerFactory)
    {
        var clientOptions = new ResponsesClientOptions
        {
            NetworkTimeout = TimeSpan.FromMinutes(5),
            RetryPolicy = new ClientRetryPolicy(0)
        };

        ResponsesClient client;
        if (!string.IsNullOrWhiteSpace(options.HostedEndpoint))
        {
            // Deployed in Foundry Agent Service: Entra auth + api-version query string.
            clientOptions.Endpoint = new Uri(options.HostedEndpoint.TrimEnd('/'));
            clientOptions.AddPolicy(new ApiVersionPolicy("v1"), PipelinePosition.PerCall);
            client = new ResponsesClient(
                new BearerTokenPolicy(WaldoCredentials.Create(), ModelClientFactory.FoundryScope), clientOptions);
        }
        else
        {
            string endpoint = configuration["services:hostedagent:http:0"]
                ?? configuration["services:hostedagent:https:0"]
                ?? throw new InvalidOperationException(
                    "Agent:Runtime is Hosted but neither Agent:HostedEndpoint nor the Aspire 'hostedagent' service reference is configured.");
            clientOptions.Endpoint = new Uri(endpoint);
            client = new ResponsesClient(new ApiKeyCredential("local-hosted-agent"), clientOptions);
        }

        return client.AsIChatClient(GiftTeam.CoordinatorName)
            .AsBuilder()
            .UseOpenTelemetry(loggerFactory, WaldoTelemetry.SourceName, o => o.EnableSensitiveData = true)
            .Build();
    }
#pragma warning restore OPENAI001

    private sealed class ApiVersionPolicy(string version) : PipelinePolicy
    {
        public override void Process(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
        {
            Apply(message);
            ProcessNext(message, pipeline, currentIndex);
        }

        public override ValueTask ProcessAsync(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
        {
            Apply(message);
            return ProcessNextAsync(message, pipeline, currentIndex);
        }

        private void Apply(PipelineMessage message)
        {
            var uri = message.Request.Uri!;
            if (!uri.Query.Contains("api-version=", StringComparison.OrdinalIgnoreCase))
            {
                var builder = new UriBuilder(uri);
                builder.Query = string.IsNullOrEmpty(builder.Query)
                    ? $"api-version={version}"
                    : builder.Query.TrimStart('?') + $"&api-version={version}";
                message.Request.Uri = builder.Uri;
            }
        }
    }
}

public static class ApiTelemetry
{
    public static readonly ActivitySource Activities = new("WaldoGifted.Api");
}
