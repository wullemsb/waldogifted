using Azure.AI.Extensions.OpenAI;
using Azure.AI.Projects;
using Azure.Core;
using Microsoft.Agents.AI;
using Microsoft.Extensions.Logging;

namespace WaldoGifted.Agents;

/// <summary>
/// Uses prompt agents that already exist in the Foundry project for some specialists. They are named with a
/// "Foundry" prefix so they don't clash with other agents in the project and show up separately in App Insights.
/// </summary>
public static class FoundryPromptAgents
{
    public const string NamePrefix = "Foundry";

    /// <summary>The specialists that run as Foundry prompt agents when Model:UseFoundryPromptAgents is on.</summary>
    public static readonly string[] Specialists = [GiftTeam.Suggestion, GiftTeam.Budget, GiftTeam.Quote];

    public static string AgentName(string specialist) => NamePrefix + specialist;

    /// <summary>
    /// Returns a factory that maps a specialist name to its Foundry prompt agent, or null when the specialist stays
    /// in-process (Foundry prompt agents disabled, or a specialist that isn't moved to Foundry).
    /// </summary>
    public static Func<string, AIAgent?>? CreateFactory(ModelOptions options, ILoggerFactory loggerFactory, TokenCredential? credential = null)
    {
        if (!options.UseFoundryPromptAgents)
        {
            return null;
        }

        var project = new AIProjectClient(new Uri(options.FoundryProjectEndpoint!), credential ?? WaldoCredentials.Create());
        return specialist =>
        {
            if (!Specialists.Contains(specialist))
            {
                return null;
            }

            string name = AgentName(specialist);
            return project
                .AsAIAgent(new AgentReference(name),
                    clientFactory: chatClient => ModelClientFactory.Instrument(chatClient, loggerFactory))
                .AsBuilder()
                .UseOpenTelemetry(WaldoTelemetry.SourceName, o => o.EnableSensitiveData = true)
                .Build();
        };
    }
}
