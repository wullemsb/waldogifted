using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace WaldoGifted.Agents;

/// <summary>
/// Demo-only endpoints so the presenter can break or slow down a specialist from the Aspire dashboard
/// without restarting. Only mapped when Demo:EnableFaultEndpoints is true; never exposed to the consumer UI.
/// </summary>
public static class DemoFaultEndpoints
{
    public static IEndpointRouteBuilder MapDemoFaultEndpoints(this IEndpointRouteBuilder app, DemoFaultOptions faults)
    {
        var group = app.MapGroup("/demo/faults");

        group.MapGet("/", () => Results.Ok(faults));

        group.MapPost("/fail/{agent}", (string agent, ILoggerFactory lf) =>
        {
            if (!IsKnown(agent)) return Results.NotFound($"Unknown agent '{agent}'.");
            faults.FailingAgent = agent;
            lf.CreateLogger("DemoFaults").LogWarning("Demo fault enabled: {AgentName} will fail", agent);
            return Results.Ok(faults);
        });

        group.MapPost("/slow/{agent}", (string agent, int? delayMs, ILoggerFactory lf) =>
        {
            if (!IsKnown(agent)) return Results.NotFound($"Unknown agent '{agent}'.");
            faults.SlowAgent = agent;
            if (delayMs is > 0) faults.SlowAgentDelayMs = delayMs.Value;
            lf.CreateLogger("DemoFaults").LogWarning("Demo fault enabled: {AgentName} will be slow", agent);
            return Results.Ok(faults);
        });

        group.MapPost("/reset", (ILoggerFactory lf) =>
        {
            faults.FailingAgent = null;
            faults.SlowAgent = null;
            lf.CreateLogger("DemoFaults").LogInformation("Demo faults reset");
            return Results.Ok(faults);
        });

        return app;
    }

    private static bool IsKnown(string agent) =>
        GiftTeam.SpecialistNames.Contains(agent, StringComparer.OrdinalIgnoreCase);
}
