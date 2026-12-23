using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace WaldoGifted.Agents;

/// <summary>
/// Lets the services pick up Waldo settings while running. The AppHost mirrors its effective "Waldo"
/// section into a JSON file (path in <see cref="SettingsFileVariable"/>) that is watched for changes.
/// </summary>
public static class WaldoLiveConfiguration
{
    public const string SettingsFileVariable = "WALDO_SETTINGS_FILE";

    /// <summary>Adds the live settings file (when configured) as the last, reloadable configuration source.</summary>
    public static IConfigurationBuilder AddWaldoLiveSettings(this IConfigurationManager configuration)
    {
        string? path = configuration[SettingsFileVariable];
        if (string.IsNullOrWhiteSpace(path))
        {
            return configuration;
        }

        return configuration.AddJsonFile(source =>
        {
            source.Path = Path.GetFileName(path);
            source.FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(Path.GetDirectoryName(Path.GetFullPath(path))!);
            source.Optional = true;
            source.ReloadOnChange = true;
            // A half-written file must never take the service down; the next change reloads it.
            source.OnLoadException = context => context.Ignore = true;
        });
    }

    /// <summary>
    /// Registers reloadable <see cref="ModelOptions"/>/<see cref="DemoFaultOptions"/>, the shared live fault switches
    /// and the <see cref="GiftTeamProvider"/> that rebuilds the agent team when the model settings change.
    /// </summary>
    public static IServiceCollection AddWaldoAgents(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<ModelOptions>(configuration.GetSection(ModelOptions.SectionName));
        services.Configure<DemoFaultOptions>(configuration.GetSection(DemoFaultOptions.SectionName));
        services.AddSingleton(sp => CreateLiveFaults(
            sp.GetRequiredService<IOptionsMonitor<DemoFaultOptions>>(),
            sp.GetRequiredService<ILoggerFactory>().CreateLogger("DemoFaults")));
        services.AddSingleton(sp => new GiftTeamProvider(
            sp.GetRequiredService<IOptionsMonitor<ModelOptions>>(),
            sp.GetRequiredService<DemoFaultOptions>(),
            sp.GetRequiredService<ILoggerFactory>()));
        return services;
    }

    /// <summary>
    /// One mutable fault instance shared by the agents and the demo fault endpoints. Configuration changes are
    /// applied only when the Faults section itself changed, so dashboard overrides survive unrelated edits.
    /// </summary>
    private static DemoFaultOptions CreateLiveFaults(IOptionsMonitor<DemoFaultOptions> monitor, ILogger logger)
    {
        DemoFaultOptions live = monitor.CurrentValue.Clone();
        DemoFaultOptions lastConfigured = monitor.CurrentValue.Clone();
        monitor.OnChange(configured =>
        {
            lock (live)
            {
                if (configured.HasSameSettings(lastConfigured))
                {
                    return;
                }

                lastConfigured = configured.Clone();
                live.CopyFrom(configured);
                logger.LogWarning(
                    "Demo faults reloaded from configuration: FailingAgent={FailingAgent}, SlowAgent={SlowAgent} ({DelayMs} ms), UseThrottledGatewayAlias={Throttled}",
                    live.FailingAgent, live.SlowAgent, live.SlowAgentDelayMs, live.UseThrottledGatewayAlias);
            }
        });
        return live;
    }
}
