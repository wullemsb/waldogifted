using System.Diagnostics;
using Microsoft.Agents.AI;
using WaldoGifted.Agents;
using WaldoGifted.ApiService;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddWaldoLiveSettings();
builder.AddServiceDefaults();
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();

builder.Services.Configure<AgentOptions>(builder.Configuration.GetSection(AgentOptions.SectionName));
builder.Services.AddWaldoAgents(builder.Configuration);
builder.Services.AddSingleton<RuntimeGiftRecommender>();
builder.Services.AddSingleton<IGiftRecommender>(sp => sp.GetRequiredService<RuntimeGiftRecommender>());

var app = builder.Build();
app.UseExceptionHandler();

var recommenders = app.Services.GetRequiredService<RuntimeGiftRecommender>();
if (recommenders.CurrentRuntime == AgentRuntime.Local)
{
    // Fail fast on invalid startup settings; never silently fall back to another route.
    // Invalid settings loaded later surface per request as "invalid_configuration".
    app.Services.GetRequiredService<GiftTeamProvider>().Validate();
}

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.MapGet("/", () => "Waldo's gift-finding API is running. POST /api/recommendations to start searching.");

app.MapGet("/api/status", () => Results.Ok(new
    {
        runtime = recommenders.CurrentRuntime.ToString(),
        route = recommenders.CurrentRoute.ToString()
    }))
    .WithName("GetStatus");

app.MapPost("/api/recommendations", async (GiftRequest? request, IGiftRecommender recommender, ILogger<Program> logger, CancellationToken ct) =>
{
    string runtime = recommenders.CurrentRuntime.ToString();
    // In hosted mode the hosted agent owns the model route; report what the API is configured with.
    string route = recommenders.CurrentRoute.ToString();
    using Activity? activity = ApiTelemetry.Activities.StartActivity("waldo.recommendation");
    activity?.SetTag("waldo.runtime", runtime);
    activity?.SetTag("waldo.route", route);
    string? traceId = Activity.Current?.TraceId.ToString();

    if (ErrorMapper.ValidateRequest(request) is { } validationError)
    {
        activity?.SetStatus(ActivityStatusCode.Error, "invalid_request");
        return Results.BadRequest(new ErrorResponse("invalid_request", validationError, traceId));
    }

    activity?.SetTag("waldo.mistake", request!.Mistake);
    try
    {
        GiftRecommendation recommendation = await recommender.RecommendAsync(request!, ct);
        activity?.SetTag("waldo.gift.title", recommendation.Title);
        activity?.SetTag("waldo.severity.score", recommendation.Severity.Score);
        WaldoTelemetry.RecommendationsCompleted.Add(1, new KeyValuePair<string, object?>("waldo.runtime", runtime));
        WaldoTelemetry.Severity.Record(recommendation.Severity.Score);
        logger.LogInformation("Waldo found {GiftTitle} for severity {Severity}", recommendation.Title, recommendation.Severity.Score);
        return Results.Ok(new RecommendationResponse(recommendation, traceId, runtime, route));
    }
    catch (Exception ex) when (!ct.IsCancellationRequested)
    {
        var (status, code, message) = ErrorMapper.Map(ex);
        activity?.SetStatus(ActivityStatusCode.Error, code);
        activity?.AddException(ex);
        WaldoTelemetry.RecommendationsFailed.Add(1,
            new KeyValuePair<string, object?>("waldo.runtime", runtime),
            new KeyValuePair<string, object?>("waldo.error.code", code));
        logger.LogError(ex, "Waldo could not find a gift ({ErrorCode}). TraceId {TraceId}", code, traceId);
        return Results.Json(new ErrorResponse(code, message, traceId), statusCode: status);
    }
})
.WithName("CreateRecommendation");

if (builder.Configuration.GetValue<bool>("Demo:EnableFaultEndpoints"))
{
    app.MapDemoFaultEndpoints(app.Services.GetRequiredService<DemoFaultOptions>());
}

app.MapDefaultEndpoints();
app.Run();

public partial class Program;

