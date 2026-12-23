# WaldoGifted health model

An Azure Monitor health model (`Microsoft.CloudHealth/healthmodels`, API `2026-11-01`) for the WaldoGifted demo.
It answers one question: **can Waldo find my gift right now?**

## Health intent (accepted 2026-12-07)

```mermaid
graph TD
  root[waldogifted-health] --> outcome[Waldo finds my gift]
  outcome --> web[Web frontend]
  outcome --> api[Recommendation API]
  api --> coord[WaldoCoordinator]
  coord --> eval[EvaluatorAgent]
  coord --> sugg[SuggestionAgent]
  coord --> budget[BudgetAgent]
  coord --> quote[QuoteAgent]
  coord --> foundry[Foundry model]
```

| Entity | Signal | Degraded | Unhealthy |
| --- | --- | --- | --- |
| Waldo finds my gift | Failed recommendations (%) | > 5 | > 20 |
| | Recommendation p95 (s) | > 120 | none ¹ |
| Web frontend | Server errors (%) | > 5 | none ¹ |
| Recommendation API | Server errors (%) | > 5 | > 20 |
| Each specialist | Failed invocations | none | > 0 |
| | p95 duration (ms) | > 30000 | none ¹ |
| Foundry model | Throttled calls (429) | > 0 | none ¹ |
| | Server errors (%) | none | > 5 |
| | Resource Health | platform | platform |

- Every non-root entity rolls up with **WorstOf** and `impact: Standard`, so a failing specialist makes the whole outcome Unhealthy.
- Specialist signals cover both the local agent and its `Foundry` prompt agent variant (`waldo.specialist X` and `waldo.specialist FoundryX`).
- Each query returns exactly **one record with one numeric column, `value`** (set as `valueColumnName`), as the health model requires. A `summarize` without `by` always yields one row, so a window without traffic (`PT30M`) reports `0` and the signal is Healthy, not Unknown.
- All queries filter on `AppRoleName in ('apiservice', 'hostedagent')` or `'webfrontend'`, because the workspace is shared with other apps.

¹ The API requires an unhealthy rule on every signal. Where the intent has no unhealthy band, the rule uses an unreachable threshold (`999999999`).

## Files

- `main.bicep` holds the model, auth setting, entities and relationships.
- `main.bicepparam` holds the resolved parameters for `Cloudbrew2023`.

## Operation plan (review only, not executed)

Scope:
- Subscription `12185b91-c332-411b-976a-a685bdece256`, resource group `Cloudbrew2023`.
- Location `germanywestcentral`.
- Resource group deployment, incremental mode.

Precondition: the health model `waldogifted-health` **must not exist** yet. This was not checked on 2026-12-07.

Operations, in order:

1. **Create the health model.** `Microsoft.CloudHealth/healthmodels/waldogifted-health`, with a system-assigned identity.
2. **Create the auth setting.** `.../authenticationsettings/system-identity` (ManagedIdentity, SystemAssigned).
3. **Create 9 entities:**
   - `waldo-finds-gift`
   - `web-frontend`
   - `recommendation-api`
   - `waldo-coordinator`
   - `evaluator-agent`, `suggestion-agent`, `budget-agent`, `quote-agent`
   - `foundry-model`
4. **Create 9 relationships.** They link the root to the outcome, the outcome to the web frontend and API, the API to the coordinator, and the coordinator to the 4 specialists and the Foundry model.

```powershell
az deployment group what-if -g Cloudbrew2023 --subscription 12185b91-c332-411b-976a-a685bdece256 -f main.bicep -p main.bicepparam
az deployment group create  -g Cloudbrew2023 --subscription 12185b91-c332-411b-976a-a685bdece256 -f main.bicep -p main.bicepparam
```

### Identity and role grants (separate operations, after deployment)

The model's managed identity (output `healthModelPrincipalId`) needs read access, or signals stay Unknown:

| Role | Scope |
| --- | --- |
| Log Analytics Reader | `/subscriptions/12185b91-c332-411b-976a-a685bdece256/resourceGroups/Cloudbrew2023/providers/Microsoft.OperationalInsights/workspaces/cloudbrew2026-resource-logs` |
| Reader (for Resource Health) | `/subscriptions/12185b91-c332-411b-976a-a685bdece256/resourceGroups/Cloudbrew2023/providers/Microsoft.CognitiveServices/accounts/cloudbrew2026-resource` |
| Reader | each Container App you bind through `webfrontendContainerAppId` or `apiserviceContainerAppId` |

```powershell
$principalId = az deployment group show -g Cloudbrew2023 -n main --query properties.outputs.healthModelPrincipalId.value -o tsv
az role assignment create --assignee-object-id $principalId --assignee-principal-type ServicePrincipal --role "Log Analytics Reader" --scope <workspace id>
az role assignment create --assignee-object-id $principalId --assignee-principal-type ServicePrincipal --role "Reader" --scope <foundry account id>
```

## Checks and known gaps

- `az bicep build` and `az bicep build-params` succeed with no warnings.
- The query shapes were run against `cloudbrew2026-resource-logs` on 2026-12-07. Each returned exactly one row with one `value` column, both over 30 days and over a 1-minute window with no traffic (value `0`). 30-day values:
  - failure rate 50%
  - p95 94.5 s
  - QuoteAgent failures 0, p95 7747.3 ms
  - Foundry 429 count 0
- These checks were **not** run:
  - `what-if`
  - deployment
  - a check of evaluated health state
  - whether `GreaterThan` is inclusive at the boundary
  - whether `signals: []` is accepted for Resource-Health-only bindings
- App Insights ingestion is 2–5 minutes behind, so health lags the demo by a few minutes.
- The `apiservice` is not deployed as a Container App. The telemetry comes from local runs that use the `cloudbrew2026-resource-appinsights` connection string. The deployed `webfrontend` sends to a different App Insights resource (`appinsights-w5v7lrrhxwmn4`), so the container app bindings are left empty by default.
