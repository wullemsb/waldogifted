using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Foundry.Hosting;
using WaldoGifted.Agents;

var builder = WebApplication.CreateBuilder(args);

// Foundry Agent Service expects the container on 8088 (Aspire injects DEFAULT_AD_PORT for AsHostedAgent).
string? port = builder.Configuration["DEFAULT_AD_PORT"]
    ?? (builder.Configuration["FOUNDRY_PROJECT_ENDPOINT"] is { Length: > 0 } ? "8088" : null);
if (port is not null)
{
    builder.WebHost.UseUrls($"http://+:{port}");
}

builder.Configuration.AddWaldoLiveSettings();
builder.AddServiceDefaults();

builder.Services.AddWaldoAgents(builder.Configuration);
// Inside Foundry Agent Service the platform injects the project endpoint and model deployment.
builder.Services.PostConfigure<ModelOptions>(modelOptions =>
{
    string? projectEndpoint = builder.Configuration["FOUNDRY_PROJECT_ENDPOINT"];
    if (string.IsNullOrWhiteSpace(modelOptions.FoundryEndpoint) && !string.IsNullOrWhiteSpace(projectEndpoint))
    {
        modelOptions.FoundryEndpoint = projectEndpoint.TrimEnd('/') + "/openai/v1";
    }

    if (string.IsNullOrWhiteSpace(modelOptions.FoundryProjectEndpoint) && !string.IsNullOrWhiteSpace(projectEndpoint))
    {
        modelOptions.FoundryProjectEndpoint = projectEndpoint;
    }

    if (builder.Configuration["AZURE_AI_MODEL_DEPLOYMENT_NAME"] is { Length: > 0 } deployment)
    {
        modelOptions.Deployment = deployment;
    }
});

// The coordinator is rebuilt behind this wrapper whenever the model settings change.
builder.Services.AddSingleton<AIAgent>(sp => new LiveCoordinatorAgent(sp.GetRequiredService<GiftTeamProvider>()));
builder.Services.AddFoundryResponses();

var app = builder.Build();

// Fail fast on invalid startup settings; later invalid edits fail per request and are logged.
GiftTeamProvider giftTeam = app.Services.GetRequiredService<GiftTeamProvider>();
giftTeam.Validate();

app.MapDefaultEndpoints();
app.MapFoundryResponses();
app.MapGet("/", () => Results.Ok(new { agent = GiftTeam.CoordinatorName, route = giftTeam.CurrentModelOptions.Route.ToString() }));

if (builder.Configuration.GetValue<bool>("Demo:EnableFaultEndpoints"))
{
    app.MapDemoFaultEndpoints(app.Services.GetRequiredService<DemoFaultOptions>());
}

app.Run();
