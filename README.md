# WaldoGifted: Waldo helps you find the perfect gift

A CloudBrew 2026 observability demo in "Where's Waldo?" style. Tell Waldo what you did wrong (for example, "I forgot our
wedding anniversary") and his team of agents finds the gift that gets you out of trouble, from perfume to a romantic trip
to Paris.

Built with .NET 10, Microsoft Agent Framework (MAF), Blazor, Azure AI Foundry models and Aspire.

## Architecture

```mermaid
flowchart LR
    U[Browser] --> W[webfrontend<br/>Blazor]
    W -->|POST /api/recommendations| A[apiservice]
    A -->|Runtime=Local| C[WaldoCoordinator<br/>in-process]
    A -->|Runtime=Hosted| H[hostedagent<br/>Foundry Responses]
    H --> C2[WaldoCoordinator]
    C & C2 -->|tools| S[EvaluatorAgent · SuggestionAgent · BudgetAgent · QuoteAgent]
    S -->|Route=Direct| F[(Foundry model<br/>gpt-6-luna)]
    S -->|Route=Gateway| G[AI Gateway] --> F
```

| Project | Purpose |
| --- | --- |
| `WaldoGifted.Web` | Blazor UI: confession form, rotating "Waldo is searching" steps, result card |
| `WaldoGifted.ApiService` | `POST /api/recommendations`; chooses the Local or Hosted runtime, maps errors to friendly codes |
| `WaldoGifted.Agents` | `GiftTeam`: MAF coordinator plus four specialist agents exposed as function tools, demo faults |
| `WaldoGifted.HostedAgent` | Same coordinator hosted with the Foundry Responses protocol (locally on port 8088) |
| `WaldoGifted.AppHost` | Aspire orchestration, config forwarding, dashboard fault commands, Azure publish model |
| `WaldoGifted.ServiceDefaults` | OpenTelemetry (incl. `Microsoft.Agents.AI` / `Microsoft.Extensions.AI` sources) and Azure Monitor exporter |
| `WaldoGifted.Tests` | Unit tests (parser, options, error mapping, coordinator tool order with a scripted chat client, OpenTelemetry-based agent behaviour tests) |

Each recommendation produces one distributed trace:
`POST /api/recommendations` → `invoke_agent WaldoCoordinator` → `execute_tool evaluate_mistake / suggest_gift /
estimate_budget / write_quote` → `invoke_agent <Specialist>` → `chat gpt-6-luna`.

## Run locally

Prerequisites: .NET 10 SDK, Aspire CLI, `az login` with an account that has the **Azure AI User** role on the Foundry
resource.

```powershell
cd Demo
aspire start --apphost WaldoGifted.AppHost\WaldoGifted.AppHost.csproj
```

Open the dashboard link printed by the CLI, then the `webfrontend` endpoint. A recommendation takes 45 to 100 seconds
(the coordinator is a reasoning model and calls four specialists in sequence).

Locally the apps use developer credentials (Azure CLI, azd, Visual Studio); managed identity is only tried when running in
Azure (see `WaldoCredentials`).

To send telemetry to Application Insights while running locally, set the AppHost connection string:

```powershell
dotnet user-secrets --project WaldoGifted.AppHost set ConnectionStrings:appinsights "<connection string>"
```

To call the AI Gateway with an API key instead of Entra ID, store the key the same way (read when the AppHost starts):

```powershell
dotnet user-secrets --project WaldoGifted.AppHost set Parameters:gateway-api-key "<gateway key>"
```

## Configuration switches

All switches live in the `Waldo` section of `WaldoGifted.AppHost\appsettings.json`.

**Change settings from the Aspire dashboard (local run).** The dashboard has a `waldo` resource whose state shows the
current runtime and route (with "faults on" when a fault is set), and whose properties list every setting. Its commands:

- **Change Waldo settings** opens a dialog prefilled with the current values (runtime, hosted endpoint, route, endpoints,
  aliases and faults). It validates the combination (for example `Gateway` needs a gateway endpoint and alias) and applies it
  to the running services on the next request.
- **Reset to appsettings.json** drops all dashboard changes. From the CLI:
  `aspire resource waldo reset-waldo-settings --apphost WaldoGifted.AppHost\WaldoGifted.AppHost.csproj`.

Dashboard changes are in-memory overrides on top of `appsettings.json` (`waldo.DashboardOverrides` shows how many). They last
until the AppHost stops, and edits to `appsettings.json` still apply to every setting you did not override. The gateway API
key is not part of the dialog; it stays a parameter / user secret.

**Live reload (local run).** You can also edit and save `WaldoGifted.AppHost\appsettings.json`: the AppHost
mirrors its effective `Waldo` section (including dashboard overrides) into `WaldoGifted.AppHost\obj\waldo.live.json` (passed to the services as
`WALDO_SETTINGS_FILE`), and `apiservice` and `hostedagent` reload it within a second or two — no restart needed.
Runtime, route, model/gateway settings and faults are applied to the next request; the agent team is rebuilt when the model
settings change (the services log "Waldo picked up new model settings" / "Demo faults reloaded from configuration").
Requests already in flight finish with the settings they started with. An invalid combination (for example `Route=Gateway`
without a gateway endpoint) is reported per request as HTTP 500 `invalid_configuration` until you fix the file. Dashboard
fault commands still override faults until the `Faults` section itself changes in the file.

Environment variables (for example `$env:Waldo__Agent__Runtime='Hosted'`) and user secrets still work, but are only read when
the AppHost starts. When publishing, the settings are forwarded to the services as `Agent__*`, `Model__*` and `Faults__*`
environment variables, so changes in Azure need a redeploy.

| Setting | Values | Effect |
| --- | --- | --- |
| `Waldo:Agent:Runtime` | `Local` (default), `Hosted` | Run the coordinator in-process, or call the hosted agent over the Responses protocol |
| `Waldo:Agent:HostedEndpoint` | URL | Hosted agent base URL in Azure: `{projectEndpoint}/agents/{name}/endpoint/protocols/openai`. Locally the `hostedagent` resource is used automatically |
| `Waldo:Model:Route` | `Direct` (default), `Gateway` | Call Foundry directly, or through the AI Gateway |
| `Waldo:Model:GatewayModelAlias` | alias | Model name used through the gateway |
| `Waldo:Model:GatewayThrottledModelAlias` | alias | Gateway alias with a tiny token limit, used for the throttling demo |
| `Waldo:Faults:UseThrottledGatewayAlias` | `true`/`false` | Use the throttled alias (needs `Route=Gateway`) |
| `Waldo:Faults:FailingAgent` / `SlowAgent` | agent name | Start with an agent broken or slowed down |
| `Waldo:Model:UseFoundryPromptAgents` | `true`/`false` | Use Foundry prompt agents for the Suggestion, Budget and Quote specialists |
| `Waldo:Model:FoundryProjectEndpoint` | URL | Foundry project endpoint, `https://{resource}.services.ai.azure.com/api/projects/{project}` (required when the option above is on) |
| `Parameters:gateway-api-key` | secret | Optional gateway API key; without it the gateway is called with Entra ID |

### Foundry prompt agents

When `UseFoundryPromptAgents` is `true`, three specialists are not created in-process. Instead, the app calls the latest
version of these prompt agents in the Foundry project. You have to create them yourself:

| Foundry agent name | Replaces | Suggested instructions |
| --- | --- | --- |
| `FoundrySuggestionAgent` | `SuggestionAgent` | Copy `SuggestionInstructions` from `WaldoGifted.Agents\GiftTeam.cs` |
| `FoundryBudgetAgent` | `BudgetAgent` | Copy `BudgetInstructions` |
| `FoundryQuoteAgent` | `QuoteAgent` | Copy `QuoteInstructions` |

- The `EvaluatorAgent` and the coordinator stay in-process.
- In App Insights and the Aspire traces, spans, `waldo.agent.name` and metrics use the `Foundry*` names, so you can
  compare them with the local agents.
- `FailingAgent` and `SlowAgent` still take the base names (for example `QuoteAgent`) and also apply to the Foundry
  variant.
- The Foundry agents use their own model deployment, so `Route=Gateway` and the throttled alias do not apply to them.
- The identity running the app needs the **Azure AI User** role on the Foundry project.
- You can toggle the option live from the `waldo` resource in the Aspire dashboard.

## Presenter runbook

1. **Happy path.** Click "Forgot our anniversary", then "Find my gift, Waldo!". In the Aspire dashboard **Traces** view, open
   the `apiservice` trace: the coordinator span, four `execute_tool` spans and the `chat gpt-6-luna` spans with token usage.
2. **Break an agent.** On the `apiservice` resource in the dashboard, run **Break BudgetAgent** and ask again. The UI shows
   "Waldo lost one of his helpers (BudgetAgent)" (HTTP 502 `agent_failed`); the trace shows the failing tool span with the
   exception. Run **Reset demo faults** afterwards.
3. **Slow agent.** Run **Slow down BudgetAgent (8s)** and show the latency in the trace waterfall. Reset afterwards.
4. **Hosted runtime.** On the `waldo` resource, run **Change Waldo settings**, set **Agent runtime** to Hosted and apply
   (no restart). The trace now crosses from `apiservice` into `hostedagent` (`POST /responses`), with the same agent spans on
   the other side.
5. **AI Gateway and throttling.** In the same dialog, set **Model route** to the AI Gateway (and tick **Use throttled gateway
   alias** for throttling). A 429 shows "The beach is too crowded" (`throttled`). Show the gateway metrics and logs in Azure.
   Run **Reset to appsettings.json** on the `waldo` resource afterwards.

The same fault commands are available without the dashboard:

```powershell
Invoke-RestMethod -Method Post http://localhost:5422/demo/faults/fail/BudgetAgent
Invoke-RestMethod -Method Post "http://localhost:5422/demo/faults/slow/BudgetAgent?delayMs=8000"
Invoke-RestMethod -Method Post http://localhost:5422/demo/faults/reset
Invoke-RestMethod http://localhost:5422/demo/faults
```

Fault endpoints are only mapped when `Demo:EnableFaultEndpoints=true`, which the AppHost sets in run mode only.

### Where to look in Azure

| Where | What to show |
| --- | --- |
| Application Insights → Transaction search / end-to-end transaction | Full trace from web to agents to model, including failed tool calls |
| Application Insights → Agents (preview) / Gen AI views | `invoke_agent`, `execute_tool` and `chat` spans, token usage per agent |
| Azure Monitor → Metrics and Workbooks | Request rate, failures, latency per agent, token consumption |
| Foundry portal → Tracing / Monitoring | Hosted agent runs and model calls (connect the project to the same Application Insights) |
| AI Gateway → Analytics / Logs | Token usage per alias, 429s from the throttled alias |

## AI Gateway setup (not automated)

1. The gateway endpoint is `Waldo:Model:GatewayEndpoint`. Callers need either a gateway API key
   (`Parameters:gateway-api-key`) or an Entra role on the gateway; without one, calls fail with 403 and the UI shows
   `model_access` ("Waldo's ticket to the model was rejected at the gate").
2. For the throttling demo, create a second model alias on the gateway that points at the same deployment with a very low
   token-per-minute limit, and put its name in `Waldo:Model:GatewayThrottledModelAlias`.

## Deploy to Azure

Foundry Toolkit's hosted-agent configuration uses bundled code deployment. Its package includes the hosted agent and
its referenced projects, builds `WaldoGifted.HostedAgent.slnx` locally for Linux, and uploads the publish output.
Open this folder as the workspace root and keep the Toolkit's default .NET package command.

For container deployment instead, build the root `Dockerfile` with `docker build -t waldogifted-hosted .` and select
**Container image** in Foundry Toolkit. The existing `azure.yaml` still selects bundled code deployment by default.
Foundry injects `FOUNDRY_PROJECT_ENDPOINT`; configure `AZURE_AI_MODEL_DEPLOYMENT_NAME` for the deployed model.

`aspire publish` generates the Bicep (`main.bicep` plus a module per resource). Deployment needs:

- `Parameters:foundry-account-name`: the existing Foundry account
- `Azure:SubscriptionId`, `Azure:Location` and `Azure:ResourceGroup`

> **Deploy into the Foundry account's resource group.** The Foundry project is a child of the account, so Bicep must
> create it in the account's scope. Aspire places the project module in the deployment resource group, so a Foundry
> account in a different resource group fails with `BCP165`. Set `Azure:ResourceGroup` (or the `resourceGroupName`
> of `az deployment group create`) to the group that contains the Foundry account.

```powershell
aspire publish --apphost WaldoGifted.AppHost\WaldoGifted.AppHost.csproj -o .\publish
aspire deploy  --apphost WaldoGifted.AppHost\WaldoGifted.AppHost.csproj
```

This creates:

- An Azure Container Apps environment hosting `webfrontend` and `apiservice`.
- Application Insights.
- A Foundry project `waldogifted` in the existing account, with `hostedagent` deployed as a Foundry hosted agent.
- Managed identities with Foundry roles for `apiservice` and `hostedagent`.

To use the hosted agent from the deployed API, set `Waldo:Agent:Runtime=Hosted` and `Waldo:Agent:HostedEndpoint` to
the hosted agent URL.

## Known limitations

- Latency is dominated by the reasoning model (45 to 100 seconds per recommendation).
- The gateway route and throttling demo were not verified end to end (the gateway returned 403 without a key or role).
- `aspire deploy` was only validated with `aspire publish`; the hosted agent deployment depends on preview Foundry
  hosting APIs.
- Waldo images: see [ASSETS.md](ASSETS.md) for source and attribution.

## Tests

```powershell
dotnet test WaldoGifted.Tests --filter "FullyQualifiedName!~WebTests"
```

`WebTests` starts the whole AppHost (and therefore needs Azure credentials).

`AgentTelemetryTests` validate agent behaviour from the OpenTelemetry data it emits, using the
in-memory exporter and a scripted chat client (no model needed):

- one `invoke_agent` span for the coordinator and one per specialist, a bounded number of `chat` spans, no error spans;
- `execute_tool` spans in order `evaluate_mistake` → `suggest_gift` → `estimate_budget` → `write_quote`, each one the ancestor of its specialist run;
- an injected failure shows up as an error `waldo.specialist BudgetAgent` span with an exception event, increments `waldo.specialist.failures`, and stops the chain (no `write_quote`);
- an injected slow agent is tagged `waldo.fault.injected=slow` and is the slowest specialist span.
