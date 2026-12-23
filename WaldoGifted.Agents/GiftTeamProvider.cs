using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace WaldoGifted.Agents;

/// <summary>Thrown when the current (possibly just reloaded) Waldo settings are invalid.</summary>
public sealed class WaldoConfigurationException(string message) : InvalidOperationException(message);

/// <summary>
/// Hands out the coordinator for the current model settings. The team is rebuilt on the next request after
/// the settings change; requests already running keep the team they started with.
/// </summary>
public sealed class GiftTeamProvider(
    IOptionsMonitor<ModelOptions> modelOptions,
    DemoFaultOptions faults,
    ILoggerFactory loggerFactory,
    Func<ModelOptions, DemoFaultOptions, ILoggerFactory, IChatClient>? chatClientFactory = null,
    Func<ModelOptions, ILoggerFactory, Func<string, AIAgent?>?>? foundrySpecialistsFactory = null)
{
    private readonly Func<ModelOptions, DemoFaultOptions, ILoggerFactory, IChatClient> _chatClientFactory =
        chatClientFactory ?? ((options, f, lf) => ModelClientFactory.Create(options, f, lf));
    private readonly Func<ModelOptions, ILoggerFactory, Func<string, AIAgent?>?> _foundrySpecialistsFactory =
        foundrySpecialistsFactory ?? ((options, lf) => FoundryPromptAgents.CreateFactory(options, lf));
    private readonly ILogger _logger = loggerFactory.CreateLogger<GiftTeamProvider>();
    private readonly Lock _lock = new();
    private (ModelSettings Settings, AIAgent Coordinator)? _current;

    public ModelOptions CurrentModelOptions => modelOptions.CurrentValue;

    /// <summary>Throws <see cref="WaldoConfigurationException"/> when the current settings are invalid.</summary>
    public void Validate()
    {
        IReadOnlyList<string> errors = modelOptions.CurrentValue.Validate(faults);
        if (errors.Count > 0)
        {
            throw new WaldoConfigurationException("Invalid WaldoGifted configuration: " + string.Join(" ", errors));
        }
    }

    public AIAgent GetCoordinator()
    {
        ModelOptions options = modelOptions.CurrentValue;
        var settings = ModelSettings.From(options, faults);
        lock (_lock)
        {
            if (_current is { } current && current.Settings == settings)
            {
                return current.Coordinator;
            }

            Validate();
            AIAgent coordinator = GiftTeam.CreateCoordinator(
                _chatClientFactory(options, faults, loggerFactory), faults, loggerFactory,
                _foundrySpecialistsFactory(options, loggerFactory));
            if (_current is not null)
            {
                _logger.LogWarning("Waldo picked up new model settings: Route={Route}, Model={Model}, FoundryPromptAgents={FoundryPromptAgents}",
                    options.Route, options.ResolveModel(faults), options.UseFoundryPromptAgents);
            }

            _current = (settings, coordinator);
            return coordinator;
        }
    }

    /// <summary>Everything that is baked into the chat client; fault switches read at call time are excluded.</summary>
    private sealed record ModelSettings(
        ModelRoute Route, string? FoundryEndpoint, string Deployment, string? GatewayEndpoint,
        string? GatewayModelAlias, string? GatewayThrottledModelAlias, string? GatewayApiKey, bool UseThrottledGatewayAlias,
        bool UseFoundryPromptAgents, string? FoundryProjectEndpoint)
    {
        public static ModelSettings From(ModelOptions o, DemoFaultOptions f) => new(
            o.Route, o.FoundryEndpoint, o.Deployment, o.GatewayEndpoint,
            o.GatewayModelAlias, o.GatewayThrottledModelAlias, o.GatewayApiKey, f.UseThrottledGatewayAlias,
            o.UseFoundryPromptAgents, o.FoundryProjectEndpoint);
    }
}

/// <summary>A stable <see cref="AIAgent"/> for hosts that resolve the agent once (e.g. Foundry hosting).</summary>
public sealed class LiveCoordinatorAgent(GiftTeamProvider provider) : AIAgent
{
    public override string? Name => GiftTeam.CoordinatorName;

    public override string? Description => provider.GetCoordinator().Description;

    protected override ValueTask<AgentSession> CreateSessionCoreAsync(CancellationToken cancellationToken = default) =>
        provider.GetCoordinator().CreateSessionAsync(cancellationToken);

    protected override ValueTask<JsonElement> SerializeSessionCoreAsync(AgentSession session, JsonSerializerOptions? jsonSerializerOptions = null, CancellationToken cancellationToken = default) =>
        provider.GetCoordinator().SerializeSessionAsync(session, jsonSerializerOptions, cancellationToken);

    protected override ValueTask<AgentSession> DeserializeSessionCoreAsync(JsonElement serializedState, JsonSerializerOptions? jsonSerializerOptions = null, CancellationToken cancellationToken = default) =>
        provider.GetCoordinator().DeserializeSessionAsync(serializedState, jsonSerializerOptions, cancellationToken);

    protected override Task<AgentResponse> RunCoreAsync(IEnumerable<ChatMessage> messages, AgentSession? session = null, AgentRunOptions? options = null, CancellationToken cancellationToken = default) =>
        provider.GetCoordinator().RunAsync(messages, session, options, cancellationToken);

    protected override async IAsyncEnumerable<AgentResponseUpdate> RunCoreStreamingAsync(IEnumerable<ChatMessage> messages, AgentSession? session = null, AgentRunOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var update in provider.GetCoordinator().RunStreamingAsync(messages, session, options, cancellationToken))
        {
            yield return update;
        }
    }

    public override object? GetService(Type serviceType, object? serviceKey = null) =>
        base.GetService(serviceType, serviceKey) ?? provider.GetCoordinator().GetService(serviceType, serviceKey);
}
