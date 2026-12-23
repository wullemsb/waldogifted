using Aspire.Hosting.Foundry;
using Microsoft.Extensions.Configuration;

var builder = DistributedApplication.CreateBuilder(args);

// All demo switches live in the "Waldo" configuration section (appsettings.json, user secrets or
// environment variables such as Waldo__Model__Route=Gateway). When running locally they can be changed live from the
// "waldo" resource in the dashboard (or by editing appsettings.json); when publishing they are forwarded as environment variables.
IConfigurationSection waldo = builder.Configuration.GetSection("Waldo");
bool isPublish = builder.ExecutionContext.IsPublishMode;

// Optional gateway API key. Without it, the services authenticate to the gateway with Entra ID.
IResourceBuilder<ParameterResource>? gatewayKey =
    string.IsNullOrWhiteSpace(builder.Configuration["Parameters:gateway-api-key"])
        ? null
        : builder.AddParameter("gateway-api-key", secret: true);

// Application Insights: provisioned on deploy, or an existing connection string when running locally.
var aca = isPublish ? builder.AddAzureContainerAppEnvironment("aca") : null;
IResourceBuilder<IResourceWithConnectionString>? appInsights = null;
if (isPublish)
{
    appInsights = builder.AddAzureApplicationInsights("appinsights");
}
else if (!string.IsNullOrWhiteSpace(builder.Configuration["ConnectionStrings:appinsights"]))
{
    appInsights = builder.AddConnectionString("appinsights");
}

var hostedAgent = builder.AddDotnetProject("hostedagent", "../WaldoGifted.HostedAgent/WaldoGifted.HostedAgent.csproj")
    .WithWaldoConfiguration(waldo, isPublish, "Model", "Faults")
    .WithFaultCommands(enabled: !isPublish);

if (!isPublish)
{
    hostedAgent.WithHttpHealthCheck("/health");
}

var apiService = builder.AddDotnetProject("apiservice", "../WaldoGifted.ApiService/WaldoGifted.ApiService.csproj")
    .WithWaldoConfiguration(waldo, isPublish, "Agent", "Model", "Faults")
    .WithFaultCommands(enabled: !isPublish);

if (!isPublish)
{
    // Live settings: the AppHost mirrors its "Waldo" section (plus changes made with the "waldo" resource's
    // dashboard commands) into a watched file, so the running services pick them up without a restart.
    var waldoSettings = new WaldoSettingsStore(builder.Configuration, Path.Combine(builder.AppHostDirectory, "obj", "waldo.live.json"));
    waldoSettings.Start();
    builder.AddWaldoSettings("waldo", waldoSettings);
    hostedAgent.WithEnvironment(WaldoSettingsStore.SettingsFileVariable, waldoSettings.FilePath);
    apiService.WithEnvironment(WaldoSettingsStore.SettingsFileVariable, waldoSettings.FilePath);
}

if (!isPublish)
{
    apiService.WithHttpHealthCheck("/health")
        .WithReference(hostedAgent)
        .WaitFor(hostedAgent);
}

var webFrontend = builder.AddDotnetProject("webfrontend", "../WaldoGifted.Web/WaldoGifted.Web.csproj")
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/health")
    .WithReference(apiService)
    .WaitFor(apiService);

if (aca is not null)
{
    // Deploys the coordinator as a Foundry hosted agent (Responses protocol 2.0.0) in an existing Foundry account.
    // The account must live in the resource group you deploy to: Aspire creates the Foundry project (a child of the
    // account) in the deployment resource group, and Bicep can't create a child resource in another resource group.
    var foundry = builder.AddFoundry("foundry")
        .AsExisting(builder.AddParameter("foundry-account-name"), resourceGroupParameter: null);
    var project = foundry.AddProject("cloudbrew2026");
    hostedAgent.WithReference(project).AsHostedAgent(project);

    // Gives the API a managed identity with Foundry roles, for both the Local runtime (direct model calls)
    // and the Hosted runtime (calling the hosted agent endpoint).
    apiService.WithReference(project);

    // The Foundry project is a second compute environment (for the hosted agent), so pin the web apps to ACA.
    apiService.WithComputeEnvironment(aca);
    webFrontend.WithComputeEnvironment(aca);
}

if (appInsights is not null)
{
    var connectionString = appInsights.Resource.ConnectionStringExpression;
    hostedAgent.WithEnvironment("APPLICATIONINSIGHTS_CONNECTION_STRING", connectionString);
    apiService.WithEnvironment("APPLICATIONINSIGHTS_CONNECTION_STRING", connectionString);
    webFrontend.WithEnvironment("APPLICATIONINSIGHTS_CONNECTION_STRING", connectionString);
}

if (gatewayKey is not null)
{
    apiService.WithEnvironment("Model__GatewayApiKey", gatewayKey);
    hostedAgent.WithEnvironment("Model__GatewayApiKey", gatewayKey);
}

builder.Build().Run();

internal static class WaldoResourceExtensions
{
    /// <summary>
    /// Publish mode: forwards non-empty values from Waldo:{section} as {section}__{key} environment variables.
    /// Run mode uses the live settings file instead, so a changed value is never shadowed by a stale variable.
    /// </summary>
    public static IResourceBuilder<T> WithWaldoConfiguration<T>(
        this IResourceBuilder<T> resource, IConfigurationSection waldo, bool isPublish, params string[] sections)
        where T : IResourceWithEnvironment
    {
        if (!isPublish)
        {
            return resource;
        }

        foreach (string section in sections)
        {
            foreach (var setting in waldo.GetSection(section).GetChildren())
            {
                if (!string.IsNullOrWhiteSpace(setting.Value))
                {
                    resource.WithEnvironment($"{section}__{setting.Key}", setting.Value);
                }
            }
        }

        return resource;
    }

    /// <summary>Dashboard buttons to break or slow down a specialist during the live demo.</summary>
    public static IResourceBuilder<T> WithFaultCommands<T>(this IResourceBuilder<T> resource, bool enabled)
        where T : IResourceWithEndpoints, IResourceWithEnvironment
    {
        if (!enabled)
        {
            return resource;
        }

        resource.WithEnvironment("Demo__EnableFaultEndpoints", "true");
        foreach (string agent in new[] { "EvaluatorAgent", "SuggestionAgent", "BudgetAgent", "QuoteAgent" })
        {
            resource.WithHttpCommand($"/demo/faults/fail/{agent}", $"Break {agent}",
                commandName: $"break-{agent.ToLowerInvariant()}",
                commandOptions: new HttpCommandOptions
                {
                    Method = HttpMethod.Post,
                    Description = $"Demo fault: {agent} throws on its next call.",
                    IconName = "BugArrowCounterclockwise"
                });
        }

        resource.WithHttpCommand("/demo/faults/slow/BudgetAgent?delayMs=8000", "Slow down BudgetAgent (8s)",
            commandName: "slow-budgetagent",
            commandOptions: new HttpCommandOptions { Method = HttpMethod.Post, IconName = "Timer" });
        resource.WithHttpCommand("/demo/faults/reset", "Reset demo faults",
            commandName: "reset-faults",
            commandOptions: new HttpCommandOptions { Method = HttpMethod.Post, IconName = "ArrowReset", IsHighlighted = true });
        return resource;
    }
}
