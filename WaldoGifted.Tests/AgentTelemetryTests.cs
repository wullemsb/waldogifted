using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using OpenTelemetry;
using OpenTelemetry.Trace;
using WaldoGifted.Agents;

namespace WaldoGifted.Tests;

/// <summary>
/// ActivitySource and Meter listeners are process-wide, so everything that runs the gift team
/// shares this non-parallel collection to keep captured spans and metrics deterministic.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AgentTelemetryCollection
{
    public const string Name = "Agent telemetry";
}

/// <summary>
/// Validates agent behaviour from the OpenTelemetry data it emits (the same spans that end up in
/// Application Insights), instead of from the agent's return value.
/// </summary>
[Collection(AgentTelemetryCollection.Name)]
public sealed class AgentTelemetryTests : IDisposable
{
    private static readonly ActivitySource TestSource = new("WaldoGifted.Tests");
    private static readonly string[] ExpectedTools = ["evaluate_mistake", "suggest_gift", "estimate_budget", "write_quote"];

    private readonly List<Activity> _exported = [];
    private readonly TracerProvider _tracerProvider;

    public AgentTelemetryTests()
    {
        _tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddSource(TestSource.Name)
            .AddSource(WaldoTelemetry.SourceName)
            .AddSource("Experimental.Microsoft.Agents.AI")
            .AddSource("Experimental.Microsoft.Extensions.AI")
            .AddInMemoryExporter(_exported)
            .Build()!;
    }

    public void Dispose() => _tracerProvider.Dispose();

    [Fact]
    public async Task HappyPath_ProducesOneCoordinatorRunWithFourSpecialists()
    {
        var spans = await RunGiftTeamAsync(new DemoFaultOptions());

        var agentRuns = spans.Where(s => Operation(s) == "invoke_agent").ToList();
        Assert.Single(agentRuns, s => s.DisplayName.Contains(GiftTeam.CoordinatorName));
        foreach (string specialist in GiftTeam.SpecialistNames)
        {
            Assert.Single(agentRuns, s => s.DisplayName.Contains(specialist));
        }

        // Coordinator: 4 tool-calling turns + 1 final answer; each specialist: 1 turn.
        int chatSpans = spans.Count(s => Operation(s) == "chat");
        Assert.InRange(chatSpans, 5, 9);

        Assert.DoesNotContain(spans, s => s.Status == ActivityStatusCode.Error);
    }

    [Fact]
    public async Task HappyPath_ToolsAreExecutedInTheExpectedOrder()
    {
        var spans = await RunGiftTeamAsync(new DemoFaultOptions());

        string[] toolOrder = spans
            .Where(s => Operation(s) == "execute_tool")
            .OrderBy(s => s.StartTimeUtc)
            .Select(s => s.GetTagItem("gen_ai.tool.name") as string ?? "")
            .ToArray();

        Assert.Equal(ExpectedTools, toolOrder);
    }

    [Fact]
    public async Task HappyPath_EachSpecialistRunsInsideItsToolCall()
    {
        var spans = await RunGiftTeamAsync(new DemoFaultOptions());
        var byId = spans.ToDictionary(s => s.SpanId);

        string[] toolsBySpecialist = GiftTeam.SpecialistNames
            .Select(name =>
            {
                Activity specialistRun = spans.Single(s => Operation(s) == "invoke_agent" && s.DisplayName.Contains(name));
                Activity tool = Ancestors(specialistRun, byId).First(a => Operation(a) == "execute_tool");
                Assert.Contains(Ancestors(tool, byId), a => a.DisplayName.Contains(GiftTeam.CoordinatorName));
                Assert.Contains(Ancestors(specialistRun, byId), a => a.DisplayName == $"waldo.specialist {name}");
                return tool.GetTagItem("gen_ai.tool.name") as string ?? "";
            })
            .ToArray();

        Assert.Equal(ExpectedTools, toolsBySpecialist);
    }

    [Fact]
    public async Task FailingSpecialist_IsVisibleAsErrorSpanAndStopsTheChain()
    {
        var spans = await RunGiftTeamAsync(new DemoFaultOptions { FailingAgent = GiftTeam.Budget }, expectFailure: true);

        Activity budget = Assert.Single(spans, s => s.DisplayName == $"waldo.specialist {GiftTeam.Budget}");
        Assert.Equal(ActivityStatusCode.Error, budget.Status);
        Assert.Equal("failure", budget.GetTagItem("waldo.fault.injected"));
        Assert.Contains(budget.Events, e => e.Name == "exception");

        Assert.DoesNotContain(spans, s => s.GetTagItem("gen_ai.tool.name") as string == "write_quote");
        Assert.DoesNotContain(spans, s => Operation(s) == "invoke_agent" && s.DisplayName.Contains(GiftTeam.Quote));
        Assert.DoesNotContain(spans, s => Operation(s) == "invoke_agent" && s.DisplayName.Contains(GiftTeam.Budget));

        // The healthy specialists that ran before the failure are not marked as errors.
        Assert.All(
            spans.Where(s => s.DisplayName.StartsWith("waldo.specialist") && s != budget),
            s => Assert.NotEqual(ActivityStatusCode.Error, s.Status));
    }

    [Fact]
    public async Task FailingSpecialist_IncrementsTheFailureMetric()
    {
        var failures = new List<(long Value, string? Agent)>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == WaldoTelemetry.SourceName && instrument.Name == "waldo.specialist.failures")
                {
                    l.EnableMeasurementEvents(instrument);
                }
            }
        };
        listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
        {
            string? agent = null;
            foreach (var tag in tags)
            {
                if (tag.Key == "waldo.agent.name") agent = tag.Value as string;
            }
            lock (failures) failures.Add((value, agent));
        });
        listener.Start();

        await RunGiftTeamAsync(new DemoFaultOptions { FailingAgent = GiftTeam.Budget }, expectFailure: true);

        var measurement = Assert.Single(failures);
        Assert.Equal((1L, GiftTeam.Budget), measurement);
    }

    [Fact]
    public async Task SlowSpecialist_IsTaggedAndDominatesTheTrace()
    {
        const int delayMs = 300;
        var spans = await RunGiftTeamAsync(new DemoFaultOptions { SlowAgent = GiftTeam.Budget, SlowAgentDelayMs = delayMs });

        Activity budget = Assert.Single(spans, s => s.DisplayName == $"waldo.specialist {GiftTeam.Budget}");
        Assert.Equal("slow", budget.GetTagItem("waldo.fault.injected"));
        Assert.True(budget.Duration >= TimeSpan.FromMilliseconds(delayMs - 20), $"Budget span took {budget.Duration}");

        Activity slowest = spans
            .Where(s => s.DisplayName.StartsWith("waldo.specialist"))
            .MaxBy(s => s.Duration)!;
        Assert.Same(budget, slowest);
        Assert.DoesNotContain(spans, s => s.Status == ActivityStatusCode.Error);
    }

    [Fact]
    public async Task FoundryPromptAgents_AreTrackedUnderTheirPrefixedNames()
    {
        var spans = await RunGiftTeamAsync(new DemoFaultOptions { FailingAgent = GiftTeam.Quote }, expectFailure: true, useFoundryAgents: true);

        string[] specialistSpans = spans
            .Where(s => s.DisplayName.StartsWith("waldo.specialist"))
            .OrderBy(s => s.StartTimeUtc)
            .Select(s => s.GetTagItem("waldo.agent.name") as string ?? "")
            .ToArray();
        Assert.Equal([GiftTeam.Evaluator, "FoundrySuggestionAgent", "FoundryBudgetAgent", "FoundryQuoteAgent"], specialistSpans);
        Assert.Contains(spans, s => Operation(s) == "invoke_agent" && s.DisplayName.Contains("FoundryBudgetAgent"));
        Assert.DoesNotContain(spans, s => Operation(s) == "invoke_agent" && s.DisplayName.EndsWith($" {GiftTeam.Budget}"));

        // Faults keep using the base name and fail the Foundry agent.
        Activity quote = Assert.Single(spans, s => s.DisplayName == "waldo.specialist FoundryQuoteAgent");
        Assert.Equal(ActivityStatusCode.Error, quote.Status);
    }

    /// <summary>Runs the team under a test root span and returns only the spans of that trace.</summary>
    private async Task<List<Activity>> RunGiftTeamAsync(DemoFaultOptions faults, bool expectFailure = false, bool useFoundryAgents = false)
    {
        var chat = ModelClientFactory.Instrument(new GiftTeamTests.ScriptedChatClient(), NullLoggerFactory.Instance);
        Func<string, AIAgent?>? foundryAgents = useFoundryAgents ? FakeFoundryAgents(chat) : null;
        var coordinator = GiftTeam.CreateCoordinator(chat, faults, NullLoggerFactory.Instance, foundryAgents);
        string prompt = GiftTeam.BuildPrompt(new GiftRequest("I forgot our wedding anniversary"));

        ActivityTraceId traceId;
        using (Activity root = TestSource.StartActivity("test run")!)
        {
            traceId = root.TraceId;
            if (expectFailure)
            {
                await Assert.ThrowsAnyAsync<Exception>(() => coordinator.RunAsync(prompt));
            }
            else
            {
                await coordinator.RunAsync(prompt);
            }
        }

        _tracerProvider.ForceFlush();
        return _exported.Where(s => s.TraceId == traceId && s.Source != TestSource).ToList();
    }

    private static string? Operation(Activity span) => span.GetTagItem("gen_ai.operation.name") as string;

    /// <summary>Stands in for the Foundry prompt agents: same names, played by the scripted model.</summary>
    private static Func<string, AIAgent?> FakeFoundryAgents(IChatClient chat) => specialist =>
        FoundryPromptAgents.Specialists.Contains(specialist)
            ? new ChatClientAgent(chat, new ChatClientAgentOptions
            {
                Name = FoundryPromptAgents.AgentName(specialist),
                ChatOptions = new ChatOptions { Instructions = $"You are the {specialist}." }
            }).AsBuilder().UseOpenTelemetry(WaldoTelemetry.SourceName).Build()
            : null;

    private static IEnumerable<Activity> Ancestors(Activity span, Dictionary<ActivitySpanId, Activity> byId)
    {
        while (byId.TryGetValue(span.ParentSpanId, out Activity? parent))
        {
            yield return parent;
            span = parent;
        }
    }
}
