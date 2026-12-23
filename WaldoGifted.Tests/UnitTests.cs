using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using WaldoGifted.Agents;
using WaldoGifted.ApiService;

namespace WaldoGifted.Tests;

public class RecommendationParserTests
{
    private const string ValidJson = """
        {"title":"Romantic weekend in Paris","description":"Two nights near the Eiffel Tower.",
         "severity":{"score":9,"label":"Code red","rationale":"Anniversaries are sacred."},
         "estimatedCost":{"min":800,"max":1500,"currency":"EUR"},
         "quote":"I forgot the date, never the love.","funnyExplanation":"I searched the whole beach for this one."}
        """;

    [Fact]
    public void Parse_ExtractsJsonSurroundedByChatter()
    {
        var gift = RecommendationParser.Parse("Here you go!\n```json\n" + ValidJson + "\n```\nGood luck!");

        Assert.Equal("Romantic weekend in Paris", gift.Title);
        Assert.Equal(9, gift.Severity.Score);
        Assert.Equal(800m, gift.EstimatedCost.Min);
        Assert.Equal("EUR", gift.EstimatedCost.Currency);
    }

    [Theory]
    [InlineData("no json at all")]
    [InlineData("{ not valid json }")]
    [InlineData("")]
    public void Parse_RejectsNonJson(string text) =>
        Assert.Throws<RecommendationFormatException>(() => RecommendationParser.Parse(text));

    [Theory]
    [InlineData("\"score\":9", "\"score\":11")]
    [InlineData("\"min\":800,\"max\":1500", "\"min\":1500,\"max\":800")]
    [InlineData("\"min\":800", "\"min\":-1")]
    [InlineData("\"title\":\"Romantic weekend in Paris\"", "\"title\":\"\"")]
    public void Parse_RejectsInvalidValues(string original, string replacement) =>
        Assert.Throws<RecommendationFormatException>(() => RecommendationParser.Parse(ValidJson.Replace(original, replacement)));
}

public class ModelOptionsTests
{
    [Fact]
    public void Validate_ThrottledAliasRequiresGatewayRoute()
    {
        var options = new ModelOptions { Route = ModelRoute.Direct, FoundryEndpoint = "https://foundry.example/openai/v1" };

        var errors = options.Validate(new DemoFaultOptions { UseThrottledGatewayAlias = true });

        Assert.NotEmpty(errors);
    }

    [Fact]
    public void Validate_GatewayRequiresEndpointAndAlias()
    {
        var errors = new ModelOptions { Route = ModelRoute.Gateway }.Validate(new DemoFaultOptions());

        Assert.True(errors.Count >= 2);
    }

    [Fact]
    public void Validate_FoundryPromptAgentsRequireProjectEndpoint()
    {
        var options = new ModelOptions
        {
            FoundryEndpoint = "https://foundry.example/openai/v1",
            UseFoundryPromptAgents = true
        };

        Assert.Contains(options.Validate(new DemoFaultOptions()), e => e.Contains("FoundryProjectEndpoint"));

        options.FoundryProjectEndpoint = "https://foundry.example/api/projects/waldo";
        Assert.Empty(options.Validate(new DemoFaultOptions()));
    }

    [Fact]
    public void FoundryPromptAgents_ReferencePrefixedAgentsForSuggestionBudgetAndQuoteOnly()
    {
        var options = new ModelOptions { UseFoundryPromptAgents = true, FoundryProjectEndpoint = "https://foundry.example/api/projects/waldo" };

        var factory = FoundryPromptAgents.CreateFactory(options, NullLoggerFactory.Instance, new FakeCredential());

        Assert.NotNull(factory);
        Assert.Null(factory("EvaluatorAgent"));
        Assert.Equal(
            ["FoundrySuggestionAgent", "FoundryBudgetAgent", "FoundryQuoteAgent"],
            new[] { "SuggestionAgent", "BudgetAgent", "QuoteAgent" }.Select(a => factory(a)?.Name));
        Assert.Null(FoundryPromptAgents.CreateFactory(new ModelOptions(), NullLoggerFactory.Instance, new FakeCredential()));
    }

    private sealed class FakeCredential : Azure.Core.TokenCredential
    {
        public override Azure.Core.AccessToken GetToken(Azure.Core.TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new("token", DateTimeOffset.MaxValue);

        public override ValueTask<Azure.Core.AccessToken> GetTokenAsync(Azure.Core.TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }

    [Fact]
    public void ResolveModel_UsesThrottledAliasWhenFaultEnabled()
    {
        var options = new ModelOptions
        {
            Route = ModelRoute.Gateway,
            GatewayEndpoint = "https://gateway.example/openai/v1",
            GatewayModelAlias = "normal",
            GatewayThrottledModelAlias = "throttled"
        };

        Assert.Empty(options.Validate(new DemoFaultOptions { UseThrottledGatewayAlias = true }));
        Assert.Equal("throttled", options.ResolveModel(new DemoFaultOptions { UseThrottledGatewayAlias = true }));
        Assert.Equal("normal", options.ResolveModel(new DemoFaultOptions()));
    }
}

public class ErrorMapperTests
{
    [Fact]
    public void Map_TooManyRequestsIsThrottled()
    {
        var (status, code, _) = ErrorMapper.Map(new HttpRequestException("busy", null, HttpStatusCode.TooManyRequests));

        Assert.Equal(429, status);
        Assert.Equal("throttled", code);
    }

    [Fact]
    public void Map_ForbiddenModelCallIsModelAccess()
    {
        var (status, code, _) = ErrorMapper.Map(
            new InvalidOperationException("wrapped", new HttpRequestException("no", null, HttpStatusCode.Forbidden)));

        Assert.Equal(502, status);
        Assert.Equal("model_access", code);
    }

    [Fact]
    public void Map_SpecialistFailureIsAgentFailed()
    {
        var (status, code, message) = ErrorMapper.Map(
            new InvalidOperationException("wrapper", new SpecialistFailedException("BudgetAgent", "Demo fault")));

        Assert.Equal(502, status);
        Assert.Equal("agent_failed", code);
        Assert.DoesNotContain("Demo fault", message);
    }

    [Fact]
    public void Map_InvalidAnswer() =>
        Assert.Equal("invalid_answer", ErrorMapper.Map(new RecommendationFormatException("bad")).Code);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ValidateRequest_RequiresMistake(string? mistake) =>
        Assert.NotNull(ErrorMapper.ValidateRequest(new GiftRequest(mistake!)));

    [Fact]
    public void ValidateRequest_RejectsTooLongMistake() =>
        Assert.NotNull(ErrorMapper.ValidateRequest(new GiftRequest(new string('x', ErrorMapper.MaxMistakeLength + 1))));
}

[Collection(AgentTelemetryCollection.Name)]
public class GiftTeamTests
{
    [Fact]
    public async Task Coordinator_CallsAllSpecialistsInOrder()
    {
        var chat = new ScriptedChatClient();
        var coordinator = GiftTeam.CreateCoordinator(chat, new DemoFaultOptions(), NullLoggerFactory.Instance);

        var response = await coordinator.RunAsync(GiftTeam.BuildPrompt(new GiftRequest("I forgot our anniversary")));
        var gift = RecommendationParser.Parse(response.ToString());

        Assert.Equal(["evaluate_mistake", "suggest_gift", "estimate_budget", "write_quote"], chat.ToolCalls);
        Assert.Equal(["EvaluatorAgent", "SuggestionAgent", "BudgetAgent", "QuoteAgent"], chat.SpecialistCalls);
        Assert.Equal("Paris", gift.Title);
    }

    [Fact]
    public async Task Coordinator_FailsWholeRunWhenSpecialistFails()
    {
        var chat = new ScriptedChatClient();
        var faults = new DemoFaultOptions { FailingAgent = "BudgetAgent" };
        var coordinator = GiftTeam.CreateCoordinator(chat, faults, NullLoggerFactory.Instance);

        var ex = await Assert.ThrowsAnyAsync<Exception>(() =>
            coordinator.RunAsync(GiftTeam.BuildPrompt(new GiftRequest("I forgot our anniversary"))));

        Assert.Equal("agent_failed", ErrorMapper.Map(ex).Code);
        Assert.DoesNotContain("BudgetAgent", chat.SpecialistCalls);
        Assert.DoesNotContain("write_quote", chat.ToolCalls);
    }

    /// <summary>Plays the coordinator (one tool call per turn) and the four specialists without a real model.</summary>
    internal sealed class ScriptedChatClient : IChatClient
    {
        private static readonly string[] Tools = ["evaluate_mistake", "suggest_gift", "estimate_budget", "write_quote"];

        public List<string> ToolCalls { get; } = [];
        public List<string> SpecialistCalls { get; } = [];

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var list = messages.ToList();
            string instructions = (options?.Instructions ?? "") + string.Join(' ', list.Where(m => m.Role == ChatRole.System).Select(m => m.Text));

            if (instructions.Contains("You are Waldo"))
            {
                int done = list.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Count();
                if (done < Tools.Length)
                {
                    ToolCalls.Add(Tools[done]);
                    var call = new FunctionCallContent($"call{done}", Tools[done], new Dictionary<string, object?> { ["details"] = "context" });
                    return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, [call])));
                }

                string json = JsonSerializer.Serialize(new
                {
                    title = "Paris",
                    description = "A romantic weekend.",
                    severity = new { score = 9, label = "Code red", rationale = "Anniversary." },
                    estimatedCost = new { min = 800, max = 1500, currency = "EUR" },
                    quote = "Sorry!",
                    funnyExplanation = "I searched everywhere."
                });
                return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, json)));
            }

            string agent = new[] { "EvaluatorAgent", "SuggestionAgent", "BudgetAgent", "QuoteAgent" }.First(instructions.Contains);
            SpecialistCalls.Add(agent);
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, $"{agent} answer")));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var update in (await GetResponseAsync(messages, options, cancellationToken)).ToChatResponseUpdates())
            {
                yield return update;
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
