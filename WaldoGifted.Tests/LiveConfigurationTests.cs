using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using WaldoGifted.Agents;
using WaldoGifted.ApiService;

namespace WaldoGifted.Tests;

/// <summary>Waldo settings changed while the services run are picked up without a restart.</summary>
[Collection(AgentTelemetryCollection.Name)]
public class LiveConfigurationTests
{
    private static IConfigurationRoot CreateConfiguration() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Model:Route"] = "Direct",
            ["Model:FoundryEndpoint"] = "https://foundry.example/openai/v1",
            ["Model:Deployment"] = "gpt-first"
        })
        .Build();

    private static (GiftTeamProvider Provider, List<string> Deployments) CreateProvider(IConfiguration configuration)
    {
        var services = new ServiceCollection().AddLogging().AddWaldoAgents(configuration).BuildServiceProvider();
        var deployments = new List<string>();
        var provider = new GiftTeamProvider(
            services.GetRequiredService<IOptionsMonitor<ModelOptions>>(),
            services.GetRequiredService<DemoFaultOptions>(),
            NullLoggerFactory.Instance,
            (options, _, _) =>
            {
                deployments.Add(options.Deployment);
                return new GiftTeamTests.ScriptedChatClient();
            });
        return (provider, deployments);
    }

    [Fact]
    public void Provider_RebuildsTheTeamOnlyWhenModelSettingsChange()
    {
        IConfigurationRoot configuration = CreateConfiguration();
        var (provider, deployments) = CreateProvider(configuration);

        var first = provider.GetCoordinator();
        configuration["Faults:SlowAgentDelayMs"] = "1234";
        configuration.Reload();
        Assert.Same(first, provider.GetCoordinator());

        configuration["Model:Deployment"] = "gpt-second";
        configuration.Reload();
        Assert.NotSame(first, provider.GetCoordinator());
        Assert.Equal(["gpt-first", "gpt-second"], deployments);
    }

    [Fact]
    public void Provider_RejectsInvalidReloadedSettingsAsInvalidConfiguration()
    {
        IConfigurationRoot configuration = CreateConfiguration();
        var (provider, _) = CreateProvider(configuration);
        provider.GetCoordinator();

        configuration["Model:Route"] = "Gateway";
        configuration.Reload();

        var exception = Assert.Throws<WaldoConfigurationException>(provider.GetCoordinator);
        Assert.Equal("invalid_configuration", ErrorMapper.Map(new AggregateException(exception)).Code);
    }

    [Fact]
    public void Faults_ApplyConfigurationChangesButKeepDashboardOverridesOnUnrelatedEdits()
    {
        IConfigurationRoot configuration = CreateConfiguration();
        var services = new ServiceCollection().AddLogging().AddWaldoAgents(configuration).BuildServiceProvider();
        var faults = services.GetRequiredService<DemoFaultOptions>();

        configuration["Faults:FailingAgent"] = "BudgetAgent";
        configuration.Reload();
        Assert.Equal("BudgetAgent", faults.FailingAgent);

        // A dashboard command overrides the fault; an unrelated model edit must not undo it.
        faults.FailingAgent = "QuoteAgent";
        configuration["Model:Deployment"] = "gpt-second";
        configuration.Reload();
        Assert.Equal("QuoteAgent", faults.FailingAgent);
    }

    [Fact]
    public async Task LiveSettingsFile_ReloadsWhenTheFileChanges()
    {
        string directory = Directory.CreateTempSubdirectory("waldo-live-").FullName;
        try
        {
            string path = Path.Combine(directory, "waldo.live.json");
            await File.WriteAllTextAsync(path, """{ "Model": { "Deployment": "gpt-first" } }""");
            var configuration = new ConfigurationManager();
            configuration[WaldoLiveConfiguration.SettingsFileVariable] = path;
            configuration.AddWaldoLiveSettings();
            Assert.Equal("gpt-first", configuration["Model:Deployment"]);

            await File.WriteAllTextAsync(path, """{ "Model": { "Deployment": "gpt-second" } }""");

            for (int i = 0; i < 100 && configuration["Model:Deployment"] != "gpt-second"; i++)
            {
                await Task.Delay(100);
            }

            Assert.Equal("gpt-second", configuration["Model:Deployment"]);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void DashboardOverrides_WinUntilResetAndKeepOtherAppSettingsEditsLive()
    {
        string directory = Directory.CreateTempSubdirectory("waldo-store-").FullName;
        try
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Waldo:Model:Route"] = "Direct",
                    ["Waldo:Model:Deployment"] = "gpt-first"
                })
                .Build();
            var store = new WaldoSettingsStore(configuration, Path.Combine(directory, "waldo.live.json"));
            store.Start();

            store.Apply(new Dictionary<string, string?> { ["Model:Route"] = "Gateway", ["Model:Deployment"] = "gpt-first" });
            Assert.Equal(1, store.OverrideCount);

            configuration["Waldo:Model:Route"] = "Direct";
            configuration["Waldo:Model:Deployment"] = "gpt-second";
            configuration.Reload();

            Assert.Equal("Gateway", store.Get("Model:Route"));
            Assert.Contains("gpt-second", File.ReadAllText(store.FilePath));

            store.ResetOverrides();
            Assert.Equal("Direct", store.Get("Model:Route"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void DashboardValidation_RejectsGatewayWithoutEndpointAndThrottlingOnDirect()
    {
        var gateway = WaldoSettingsDashboard.Validate(new Dictionary<string, string?> { ["Model:Route"] = "Gateway" })
            .Select(e => e.Key).ToList();
        Assert.Contains("Model:GatewayEndpoint", gateway);
        Assert.Contains("Model:GatewayModelAlias", gateway);

        var direct = WaldoSettingsDashboard.Validate(new Dictionary<string, string?>
        {
            ["Model:Route"] = "Direct",
            ["Model:FoundryEndpoint"] = "https://foundry.example/openai/v1",
            ["Model:Deployment"] = "gpt",
            ["Faults:UseThrottledGatewayAlias"] = "true"
        }).Select(e => e.Key);
        Assert.Equal(["Faults:UseThrottledGatewayAlias"], direct);

        var foundryAgents = WaldoSettingsDashboard.Validate(new Dictionary<string, string?>
        {
            ["Model:Route"] = "Direct",
            ["Model:FoundryEndpoint"] = "https://foundry.example/openai/v1",
            ["Model:Deployment"] = "gpt",
            ["Model:UseFoundryPromptAgents"] = "true"
        }).Select(e => e.Key);
        Assert.Equal(["Model:FoundryProjectEndpoint"], foundryAgents);
    }
}
