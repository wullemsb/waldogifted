using System.Collections.Immutable;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

/// <summary>Shows the live Waldo settings in the Aspire dashboard.</summary>
internal sealed class WaldoSettingsResource(string name) : Resource(name);

/// <summary>A "waldo" dashboard resource with commands to change the Waldo settings while the app runs.</summary>
internal static class WaldoSettingsDashboard
{
    private const string None = "none";
    private static readonly string[] Agents = ["EvaluatorAgent", "SuggestionAgent", "BudgetAgent", "QuoteAgent"];

    /// <summary>Dialog fields, in display order: configuration key, label and input type.</summary>
    private static readonly (string Key, string Label, InputType Type)[] Fields =
    [
        ("Agent:Runtime", "Agent runtime", InputType.Choice),
        ("Agent:HostedEndpoint", "Hosted agent endpoint (empty = local hostedagent)", InputType.Text),
        ("Model:Route", "Model route", InputType.Choice),
        ("Model:FoundryEndpoint", "Foundry endpoint", InputType.Text),
        ("Model:Deployment", "Foundry deployment", InputType.Text),
        ("Model:GatewayEndpoint", "AI Gateway endpoint", InputType.Text),
        ("Model:GatewayModelAlias", "Gateway model alias", InputType.Text),
        ("Model:GatewayThrottledModelAlias", "Gateway throttled model alias", InputType.Text),
        ("Model:UseFoundryPromptAgents", "Use Foundry prompt agents for Suggestion, Budget and Quote", InputType.Boolean),
        ("Model:FoundryProjectEndpoint", "Foundry project endpoint (for prompt agents)", InputType.Text),
        ("Faults:FailingAgent", "Failing agent", InputType.Choice),
        ("Faults:SlowAgent", "Slow agent", InputType.Choice),
        ("Faults:SlowAgentDelayMs", "Slow agent delay (ms)", InputType.Number),
        ("Faults:UseThrottledGatewayAlias", "Use throttled gateway alias", InputType.Boolean),
    ];

    public static IResourceBuilder<WaldoSettingsResource> AddWaldoSettings(
        this IDistributedApplicationBuilder builder, string name, WaldoSettingsStore store)
    {
        var resource = builder.AddResource(new WaldoSettingsResource(name))
            .WithInitialState(Snapshot(new CustomResourceSnapshot
            {
                ResourceType = "Waldo settings",
                Properties = []
            }, store))
            .ExcludeFromManifest()
            .WithCommand("change-waldo-settings", "Change Waldo settings",
                context => ChangeSettingsAsync(store, context),
                new CommandOptions
                {
                    Description = "Change runtime, model route and demo faults. Applied live, no restart needed.",
                    IconName = "Settings",
                    IsHighlighted = true
                })
            .WithCommand("reset-waldo-settings", "Reset to appsettings.json",
                context =>
                {
                    store.ResetOverrides();
                    context.Logger.LogInformation("Dashboard overrides cleared; using appsettings.json again.");
                    return Task.FromResult(CommandResults.Success());
                },
                new CommandOptions
                {
                    Description = "Drop the changes made in the dashboard.",
                    IconName = "ArrowReset",
                    ConfirmationMessage = "Drop all Waldo settings changed in the dashboard?"
                });

        builder.Eventing.Subscribe<BeforeStartEvent>((e, ct) =>
        {
            var notifications = e.Services.GetRequiredService<ResourceNotificationService>();
            store.Changed += () => _ = notifications.PublishUpdateAsync(resource.Resource, s => Snapshot(s, store));
            return Task.CompletedTask;
        });

        return resource;
    }

    private static CustomResourceSnapshot Snapshot(CustomResourceSnapshot snapshot, WaldoSettingsStore store)
    {
        IReadOnlyDictionary<string, string> current = store.Current();
        string Value(string key, string fallback) => current.TryGetValue(key, out string? v) ? v : fallback;

        string state = $"{Value("Agent:Runtime", "Local")} · {Value("Model:Route", "Direct")}";
        if (bool.TryParse(Value("Model:UseFoundryPromptAgents", "false"), out bool foundryAgents) && foundryAgents)
        {
            state += " · Foundry agents";
        }

        string? failing = Value("Faults:FailingAgent", "");
        string? slow = Value("Faults:SlowAgent", "");
        bool throttled = bool.TryParse(Value("Faults:UseThrottledGatewayAlias", "false"), out bool t) && t;
        bool hasFault = failing.Length > 0 || slow.Length > 0 || throttled;
        if (hasFault)
        {
            state += " · faults on";
        }

        ImmutableArray<ResourcePropertySnapshot> properties =
        [
            .. Fields.Select(f => new ResourcePropertySnapshot($"waldo.{f.Key}", Value(f.Key, "(default)"))),
            new ResourcePropertySnapshot("waldo.DashboardOverrides", store.OverrideCount),
            new ResourcePropertySnapshot("waldo.SettingsFile", store.FilePath),
        ];

        return snapshot with
        {
            State = new ResourceStateSnapshot(state, hasFault ? KnownResourceStateStyles.Warn : KnownResourceStateStyles.Success),
            Properties = properties
        };
    }

    private static async Task<ExecuteCommandResult> ChangeSettingsAsync(WaldoSettingsStore store, ExecuteCommandContext context)
    {
        var interactions = context.Services.GetRequiredService<IInteractionService>();
        if (!interactions.IsAvailable)
        {
            return CommandResults.Failure("The interaction service is not available.");
        }

        IReadOnlyDictionary<string, string> current = store.Current();
        List<InteractionInput> inputs = Fields.Select(f => CreateInput(f.Key, f.Label, f.Type, current)).ToList();

        var result = await interactions.PromptInputsAsync(
            "Waldo settings",
            "Changes are applied to the running services on the next request. They last until the AppHost stops or you reset them.",
            inputs,
            new InputsDialogInteractionOptions
            {
                PrimaryButtonText = "Apply",
                ValidationCallback = validation =>
                {
                    foreach (var (key, message) in Validate(ToValues(validation.Inputs)))
                    {
                        validation.AddValidationError(validation.Inputs[key], message);
                    }

                    return Task.CompletedTask;
                }
            },
            context.CancellationToken);

        if (result.Canceled)
        {
            return CommandResults.Canceled();
        }

        store.Apply(ToValues(result.Data));
        context.Logger.LogInformation("Waldo settings changed in the dashboard: {Settings}",
            string.Join(", ", store.Current().Select(kv => $"{kv.Key}={kv.Value}")));
        return CommandResults.Success();
    }

    private static InteractionInput CreateInput(string key, string label, InputType type, IReadOnlyDictionary<string, string> current)
    {
        string? value = current.TryGetValue(key, out string? v) ? v : null;
        return key switch
        {
            "Agent:Runtime" => Choice(key, label, value ?? "Local", [("Local", "Local (in-process)"), ("Hosted", "Hosted agent")]),
            "Model:Route" => Choice(key, label, value ?? "Direct", [("Direct", "Direct to Foundry"), ("Gateway", "Through the AI Gateway")]),
            "Faults:FailingAgent" or "Faults:SlowAgent" => Choice(key, label, value ?? None,
                [(None, "(none)"), .. Agents.Select(a => (a, a))]),
            _ => new InteractionInput
            {
                Name = key,
                Label = label,
                InputType = type,
                Value = type == InputType.Boolean ? (value ?? "false") : value
            }
        };
    }

    private static InteractionInput Choice(string key, string label, string value, (string Value, string Label)[] options) => new()
    {
        Name = key,
        Label = label,
        InputType = InputType.Choice,
        Required = true,
        Value = value,
        Options = options.Select(o => KeyValuePair.Create(o.Value, o.Label)).ToList()
    };

    private static Dictionary<string, string?> ToValues(InteractionInputCollection inputs) =>
        Fields.ToDictionary(f => f.Key, f => inputs[f.Key].Value is { } v && v != None ? v.Trim() : null);

    /// <summary>Mirrors ModelOptions.Validate so an invalid combination is rejected in the dialog itself.</summary>
    internal static IEnumerable<(string Key, string Message)> Validate(IReadOnlyDictionary<string, string?> values)
    {
        string? Get(string key) => values.TryGetValue(key, out string? v) && !string.IsNullOrWhiteSpace(v) ? v : null;
        static bool IsUrl(string? value) => Uri.TryCreate(value, UriKind.Absolute, out _);

        bool throttled = bool.TryParse(Get("Faults:UseThrottledGatewayAlias"), out bool t) && t;
        if (string.Equals(Get("Model:Route") ?? "Direct", "Gateway", StringComparison.OrdinalIgnoreCase))
        {
            if (!IsUrl(Get("Model:GatewayEndpoint")))
            {
                yield return ("Model:GatewayEndpoint", "An absolute URL is required for the Gateway route.");
            }

            if (Get("Model:GatewayModelAlias") is null)
            {
                yield return ("Model:GatewayModelAlias", "Required for the Gateway route.");
            }

            if (throttled && Get("Model:GatewayThrottledModelAlias") is null)
            {
                yield return ("Model:GatewayThrottledModelAlias", "Required when the throttled alias is used.");
            }
        }
        else
        {
            if (!IsUrl(Get("Model:FoundryEndpoint")))
            {
                yield return ("Model:FoundryEndpoint", "An absolute URL is required for the Direct route.");
            }

            if (Get("Model:Deployment") is null)
            {
                yield return ("Model:Deployment", "Required for the Direct route.");
            }

            if (throttled)
            {
                yield return ("Faults:UseThrottledGatewayAlias", "Only possible with the Gateway route.");
            }
        }

        if (Get("Agent:HostedEndpoint") is { } hosted && !IsUrl(hosted))
        {
            yield return ("Agent:HostedEndpoint", "Must be an absolute URL (or empty).");
        }

        if (bool.TryParse(Get("Model:UseFoundryPromptAgents"), out bool foundryAgents) && foundryAgents
            && !IsUrl(Get("Model:FoundryProjectEndpoint")))
        {
            yield return ("Model:FoundryProjectEndpoint", "An absolute URL is required when Foundry prompt agents are used.");
        }

        if (Get("Faults:SlowAgentDelayMs") is { } delay && (!int.TryParse(delay, out int ms) || ms < 0))
        {
            yield return ("Faults:SlowAgentDelayMs", "Must be a positive number of milliseconds.");
        }
    }
}
