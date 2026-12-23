// WaldoGifted health model (Azure Monitor health models, Microsoft.CloudHealth 2026-11-01).
// Intent: see README.md in this folder. Deploy into the resource group that hosts the model.

@minLength(3)
@maxLength(44)
param healthModelName string = 'waldogifted-health'

param location string = resourceGroup().location

@description('Log Analytics workspace behind the App Insights resource that receives the WaldoGifted telemetry.')
param logAnalyticsWorkspaceId string

@description('Foundry (Cognitive Services) account used by the agents.')
param foundryAccountId string

@description('Host name of the Foundry endpoint, as it appears in AppDependencies.Target.')
param foundryHost string


@description('Optional: deployed webfrontend Container App. Leave empty to skip the Resource Health binding.')
param webfrontendContainerAppId string = ''

@description('Optional: deployed apiservice Container App. Leave empty to skip the Resource Health binding.')
param apiserviceContainerAppId string = ''

@description('Evaluation window for the log-based signals.')
param timeGrain string = 'PT30M'

var authName = 'system-identity'
var appRoles = '\'apiservice\', \'hostedagent\''
// The API requires an unhealthy rule on every signal. Signals whose accepted intent has no unhealthy band
// use this unreachable threshold, so they can only turn the entity Degraded.
var noUnhealthyBand = 999999999

// Queries return no row when there is no traffic, so the signal is Unknown instead of Healthy.
var recommendationRequests = 'AppRequests | where AppRoleName == \'apiservice\' and Name == \'POST /api/recommendations\''

var specialists = [
  { name: 'evaluator-agent', displayName: 'EvaluatorAgent', spans: '\'waldo.specialist EvaluatorAgent\'' }
  { name: 'suggestion-agent', displayName: 'SuggestionAgent (local or Foundry)', spans: '\'waldo.specialist SuggestionAgent\', \'waldo.specialist FoundrySuggestionAgent\'' }
  { name: 'budget-agent', displayName: 'BudgetAgent (local or Foundry)', spans: '\'waldo.specialist BudgetAgent\', \'waldo.specialist FoundryBudgetAgent\'' }
  { name: 'quote-agent', displayName: 'QuoteAgent (local or Foundry)', spans: '\'waldo.specialist QuoteAgent\', \'waldo.specialist FoundryQuoteAgent\'' }
]

func specialistSpans(appRoles string, spans string) string =>
  'AppDependencies | where AppRoleName in (${appRoles}) and Name in (${spans})'

func httpCalls(appRoles string, targetFilter string) string =>
  'AppDependencies | where AppRoleName in (${appRoles}) and DependencyType == \'HTTP\' and ${targetFilter}'

// Every signal query returns exactly one record with one numeric column named 'value'.
// A summarize without 'by' always yields one row, so a window without traffic reports 0.
func countQuery(source string, predicate string) string =>
  '${source} | summarize value = countif(${predicate})'

func percentQuery(source string, failedPredicate string) string =>
  '${source} | summarize total = count(), failed = countif(${failedPredicate}) | project value = iff(total == 0, 0.0, round(100.0 * failed / total, 1))'

func p95Query(source string, divisor string) string =>
  '${source} | summarize p95 = percentile(DurationMs, 95) | project value = iff(isnull(p95), 0.0, round(todouble(p95) / ${divisor}, 1))'

func containerAppBinding(id string, auth string) object => empty(id) ? {} : {
  azureResource: {
    authenticationSetting: auth
    azureResourceId: id
    resourceHealth: { enabled: 'Enabled' }
    signals: []
  }
}

resource healthModel 'Microsoft.CloudHealth/healthmodels@2026-11-01' = {
  name: healthModelName
  location: location
  identity: { type: 'SystemAssigned' }
  properties: {}
}

resource auth 'Microsoft.CloudHealth/healthmodels/authenticationsettings@2026-11-01' = {
  parent: healthModel
  name: authName
  properties: {
    displayName: 'Health model system-assigned identity'
    authenticationKind: 'ManagedIdentity'
    managedIdentityName: 'SystemAssigned'
  }
}

// O1: the user gets a gift recommendation.
resource outcome 'Microsoft.CloudHealth/healthmodels/entities@2026-11-01' = {
  parent: healthModel
  name: 'waldo-finds-gift'
  properties: {
    displayName: 'Waldo finds my gift'
    impact: 'Standard'
    signalGroups: {
      azureLogAnalytics: {
        authenticationSetting: auth.name
        logAnalyticsWorkspaceResourceId: logAnalyticsWorkspaceId
        signals: [
          {
            name: 'recommendation-failure-rate'
            displayName: 'Failed recommendations (%)'
            signalKind: 'LogAnalyticsQuery'
            queryText: percentQuery(recommendationRequests, 'Success == false')
            valueColumnName: 'value'
            timeGrain: timeGrain
            refreshInterval: 'PT1M'
            dataUnit: 'Percent'
            evaluationRules: {
              degradedRule: { operator: 'GreaterThan', threshold: 5 }
              unhealthyRule: { operator: 'GreaterThan', threshold: 20 }
            }
          }
          {
            name: 'recommendation-p95-duration'
            displayName: 'Recommendation p95 duration (s)'
            signalKind: 'LogAnalyticsQuery'
            queryText: p95Query(recommendationRequests, '1000.0')
            valueColumnName: 'value'
            timeGrain: timeGrain
            refreshInterval: 'PT1M'
            dataUnit: 'Seconds'
            evaluationRules: {
              degradedRule: { operator: 'GreaterThan', threshold: 120 }
              unhealthyRule: { operator: 'GreaterThan', threshold: noUnhealthyBand }
            }
          }
        ]
      }
      dependencies: { aggregationType: 'WorstOf' }
    }
  }
}

resource webFrontend 'Microsoft.CloudHealth/healthmodels/entities@2026-11-01' = {
  parent: healthModel
  name: 'web-frontend'
  properties: {
    displayName: 'Web frontend (Blazor)'
    impact: 'Standard'
    signalGroups: union({
      azureLogAnalytics: {
        authenticationSetting: auth.name
        logAnalyticsWorkspaceResourceId: logAnalyticsWorkspaceId
        signals: [
          {
            name: 'web-5xx-rate'
            displayName: 'Server errors (%)'
            signalKind: 'LogAnalyticsQuery'
            queryText: percentQuery('AppRequests | where AppRoleName == \'webfrontend\'', 'toint(ResultCode) >= 500')
            valueColumnName: 'value'
            timeGrain: timeGrain
            refreshInterval: 'PT1M'
            dataUnit: 'Percent'
            evaluationRules: {
              degradedRule: { operator: 'GreaterThan', threshold: 5 }
              unhealthyRule: { operator: 'GreaterThan', threshold: noUnhealthyBand }
            }
          }
        ]
      }
    }, containerAppBinding(webfrontendContainerAppId, auth.name))
  }
}

resource recommendationApi 'Microsoft.CloudHealth/healthmodels/entities@2026-11-01' = {
  parent: healthModel
  name: 'recommendation-api'
  properties: {
    displayName: 'Recommendation API (apiservice)'
    impact: 'Standard'
    signalGroups: union({
      azureLogAnalytics: {
        authenticationSetting: auth.name
        logAnalyticsWorkspaceResourceId: logAnalyticsWorkspaceId
        signals: [
          {
            name: 'api-5xx-rate'
            displayName: 'Server errors (%)'
            signalKind: 'LogAnalyticsQuery'
            queryText: percentQuery('AppRequests | where AppRoleName == \'apiservice\'', 'toint(ResultCode) >= 500')
            valueColumnName: 'value'
            timeGrain: timeGrain
            refreshInterval: 'PT1M'
            dataUnit: 'Percent'
            evaluationRules: {
              degradedRule: { operator: 'GreaterThan', threshold: 5 }
              unhealthyRule: { operator: 'GreaterThan', threshold: 20 }
            }
          }
        ]
      }
      dependencies: { aggregationType: 'WorstOf' }
    }, containerAppBinding(apiserviceContainerAppId, auth.name))
  }
}

resource coordinator 'Microsoft.CloudHealth/healthmodels/entities@2026-11-01' = {
  parent: healthModel
  name: 'waldo-coordinator'
  properties: {
    displayName: 'WaldoCoordinator (local or hosted)'
    impact: 'Standard'
    signalGroups: {
      dependencies: { aggregationType: 'WorstOf' }
    }
  }
}

resource specialistEntities 'Microsoft.CloudHealth/healthmodels/entities@2026-11-01' = [for s in specialists: {
  parent: healthModel
  name: s.name
  properties: {
    displayName: s.displayName
    impact: 'Standard'
    signalGroups: {
      azureLogAnalytics: {
        authenticationSetting: auth.name
        logAnalyticsWorkspaceResourceId: logAnalyticsWorkspaceId
        signals: [
          {
            name: 'specialist-failures'
            displayName: 'Failed invocations'
            signalKind: 'LogAnalyticsQuery'
            queryText: countQuery(specialistSpans(appRoles, s.spans), 'Success == false')
            valueColumnName: 'value'
            timeGrain: timeGrain
            refreshInterval: 'PT1M'
            dataUnit: 'Count'
            evaluationRules: {
              unhealthyRule: { operator: 'GreaterThan', threshold: 0 }
            }
          }
          {
            name: 'specialist-p95-duration'
            displayName: 'p95 duration (ms)'
            signalKind: 'LogAnalyticsQuery'
            queryText: p95Query(specialistSpans(appRoles, s.spans), '1.0')
            valueColumnName: 'value'
            timeGrain: timeGrain
            refreshInterval: 'PT1M'
            dataUnit: 'MilliSeconds'
            evaluationRules: {
              degradedRule: { operator: 'GreaterThan', threshold: 30000 }
              unhealthyRule: { operator: 'GreaterThan', threshold: noUnhealthyBand }
            }
          }
        ]
      }
    }
  }
}]

resource foundryModel 'Microsoft.CloudHealth/healthmodels/entities@2026-11-01' = {
  parent: healthModel
  name: 'foundry-model'
  properties: {
    displayName: 'Foundry model and prompt agents'
    impact: 'Standard'
    signalGroups: {
      azureResource: {
        authenticationSetting: auth.name
        azureResourceId: foundryAccountId
        resourceHealth: { enabled: 'Enabled' }
        signals: []
      }
      azureLogAnalytics: {
        authenticationSetting: auth.name
        logAnalyticsWorkspaceResourceId: logAnalyticsWorkspaceId
        signals: [
          {
            name: 'foundry-throttled'
            displayName: 'Throttled calls (429)'
            signalKind: 'LogAnalyticsQuery'
            queryText: countQuery(httpCalls(appRoles, 'Target startswith \'${foundryHost}\''), 'ResultCode == \'429\'')
            valueColumnName: 'value'
            timeGrain: timeGrain
            refreshInterval: 'PT1M'
            dataUnit: 'Count'
            evaluationRules: {
              degradedRule: { operator: 'GreaterThan', threshold: 0 }
              unhealthyRule: { operator: 'GreaterThan', threshold: noUnhealthyBand }
            }
          }
          {
            name: 'foundry-server-errors'
            displayName: 'Server errors (%)'
            signalKind: 'LogAnalyticsQuery'
            queryText: percentQuery(httpCalls(appRoles, 'Target startswith \'${foundryHost}\''), 'toint(ResultCode) >= 500')
            valueColumnName: 'value'
            timeGrain: timeGrain
            refreshInterval: 'PT1M'
            dataUnit: 'Percent'
            evaluationRules: {
              unhealthyRule: { operator: 'GreaterThan', threshold: 5 }
            }
          }
        ]
      }
    }
  }
}

// Relationships: health flows from childEntityName to parentEntityName.
resource rootToOutcome 'Microsoft.CloudHealth/healthmodels/relationships@2026-11-01' = {
  parent: healthModel
  name: 'root-outcome'
  properties: {
    parentEntityName: healthModel.name
    childEntityName: outcome.name
  }
}

resource outcomeToWeb 'Microsoft.CloudHealth/healthmodels/relationships@2026-11-01' = {
  parent: healthModel
  name: 'outcome-web-frontend'
  properties: {
    parentEntityName: outcome.name
    childEntityName: webFrontend.name
  }
}

resource outcomeToApi 'Microsoft.CloudHealth/healthmodels/relationships@2026-11-01' = {
  parent: healthModel
  name: 'outcome-recommendation-api'
  properties: {
    parentEntityName: outcome.name
    childEntityName: recommendationApi.name
  }
}

resource apiToCoordinator 'Microsoft.CloudHealth/healthmodels/relationships@2026-11-01' = {
  parent: healthModel
  name: 'api-coordinator'
  properties: {
    parentEntityName: recommendationApi.name
    childEntityName: coordinator.name
  }
}

resource coordinatorToSpecialists 'Microsoft.CloudHealth/healthmodels/relationships@2026-11-01' = [for (s, i) in specialists: {
  parent: healthModel
  name: 'coordinator-${s.name}'
  properties: {
    parentEntityName: coordinator.name
    childEntityName: specialistEntities[i].name
  }
}]

resource coordinatorToFoundry 'Microsoft.CloudHealth/healthmodels/relationships@2026-11-01' = {
  parent: healthModel
  name: 'coordinator-foundry-model'
  properties: {
    parentEntityName: coordinator.name
    childEntityName: foundryModel.name
  }
}


output healthModelId string = healthModel.id
output healthModelPrincipalId string = healthModel.identity.principalId
