using System.ClientModel;
using System.ClientModel.Primitives;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using OpenAI.Responses;

namespace WaldoGifted.Agents;

#pragma warning disable OPENAI001
public static class ModelClientFactory
{
    public const string FoundryScope = "https://ai.azure.com/.default";
    public const string GatewayScope = "https://ai.gateway.azure.com/.default";

    /// <summary>Creates an instrumented chat client for the configured route (Direct Foundry or AI Gateway).</summary>
    public static IChatClient Create(
        ModelOptions options,
        DemoFaultOptions faults,
        ILoggerFactory loggerFactory,
        TokenCredential? credential = null)
    {
        IReadOnlyList<string> errors = options.Validate(faults);
        if (errors.Count > 0)
        {
            throw new InvalidOperationException("Invalid model configuration: " + string.Join(" ", errors));
        }

        credential ??= WaldoCredentials.Create();
        string model = options.ResolveModel(faults);
        ResponsesClient client = options.Route == ModelRoute.Gateway
            ? CreateGatewayClient(options, credential)
            : CreateFoundryClient(options, credential);

        return Instrument(client.AsIChatClient(model), loggerFactory);
    }

    /// <summary>Adds the gen_ai "chat" spans and metrics that every model call emits.</summary>
    public static IChatClient Instrument(IChatClient chatClient, ILoggerFactory loggerFactory) =>
        chatClient.AsBuilder()
            .UseOpenTelemetry(loggerFactory, WaldoTelemetry.SourceName, o => o.EnableSensitiveData = true)
            .Build();

    private static ResponsesClient CreateFoundryClient(ModelOptions options, TokenCredential credential)
    {
        var clientOptions = new ResponsesClientOptions
        {
            Endpoint = new Uri(options.FoundryEndpoint!),
            NetworkTimeout = TimeSpan.FromMinutes(5)
        };
        return new ResponsesClient(new BearerTokenPolicy(credential, FoundryScope), clientOptions);
    }

    private static ResponsesClient CreateGatewayClient(ModelOptions options, TokenCredential credential)
    {
        var clientOptions = new ResponsesClientOptions
        {
            Endpoint = new Uri(options.GatewayEndpoint!),
            NetworkTimeout = TimeSpan.FromMinutes(5),
            // Let 429s from the gateway surface so the throttling scenario is visible.
            RetryPolicy = new ClientRetryPolicy(0)
        };

        if (!string.IsNullOrWhiteSpace(options.GatewayApiKey))
        {
            clientOptions.AddPolicy(new GatewayApiKeyPolicy(options.GatewayApiKey), PipelinePosition.BeforeTransport);
            return new ResponsesClient(new ApiKeyCredential("gateway-api-key-auth"), clientOptions);
        }

        return new ResponsesClient(new BearerTokenPolicy(credential, GatewayScope), clientOptions);
    }

    /// <summary>The standalone AI Gateway expects an Api-Key header instead of Authorization: Bearer.</summary>
    private sealed class GatewayApiKeyPolicy(string apiKey) : PipelinePolicy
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
            message.Request.Headers.Remove("Authorization");
            message.Request.Headers.Set("Api-Key", apiKey);
        }
    }
}
#pragma warning restore OPENAI001
