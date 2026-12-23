@description('The location for the resource(s) to be deployed.')
param location string = resourceGroup().location

param tags object = { }

param userPrincipalId string = ''

param foundry_account_name string

param cloudbrew2026_acr_outputs_name string

resource foundry 'Microsoft.CognitiveServices/accounts@2025-09-01' existing = {
  name: foundry_account_name
}

resource cloudbrew2026 'Microsoft.CognitiveServices/accounts/projects@2025-09-01' = {
  name: 'cloudbrew2026'
  location: location
  identity: {
    type: 'SystemAssigned'
  }
  properties: {
    displayName: 'cloudbrew2026'
  }
  tags: {
    'aspire-resource-name': 'cloudbrew2026'
  }
  parent: foundry
}

resource cloudbrew2026_acr 'Microsoft.ContainerRegistry/registries@2025-04-01' existing = {
  name: cloudbrew2026_acr_outputs_name
}

resource cloudbrew2026_acr_AcrPull 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(cloudbrew2026_acr.id, cloudbrew2026.id, subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '7f951dda-4ed3-4680-a7ca-43fe172d538d'))
  properties: {
    principalId: cloudbrew2026.identity.principalId
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '7f951dda-4ed3-4680-a7ca-43fe172d538d')
    principalType: 'ServicePrincipal'
  }
  scope: cloudbrew2026_acr
}

resource cloudbrew2026_ai 'Microsoft.Insights/components@2020-02-02' = {
  name: 'cloudbrew2026-ai'
  kind: 'web'
  location: location
  properties: {
    Application_Type: 'web'
  }
  tags: tags
}

resource cloudbrew2026_ai_MonitoringMetricsPublisher 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(cloudbrew2026_ai.id, cloudbrew2026.id, subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '3913510d-42f4-4e42-8a64-420c390055eb'))
  properties: {
    principalId: cloudbrew2026.identity.principalId
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '3913510d-42f4-4e42-8a64-420c390055eb')
    principalType: 'ServicePrincipal'
  }
  scope: cloudbrew2026_ai
}

resource cloudbrew2026_ai_conn 'Microsoft.CognitiveServices/accounts/projects/connections@2026-03-01' = {
  name: 'cloudbrew2026-ai-conn'
  properties: {
    isSharedToAll: false
    metadata: {
      ApiType: 'Azure'
      ResourceId: cloudbrew2026_ai.id
      location: cloudbrew2026_ai.location
    }
    target: cloudbrew2026_ai.id
    authType: 'ApiKey'
    credentials: {
      key: cloudbrew2026_ai.properties.ConnectionString
    }
    category: 'AppInsights'
  }
  parent: cloudbrew2026
}

output id string = cloudbrew2026.id

output name string = '${foundry.name}/cloudbrew2026'

output endpoint string = cloudbrew2026.properties.endpoints['AI Foundry API']

output endpointOrigin string = join(take(split(cloudbrew2026.properties.endpoints['AI Foundry API'], '/'), 3), '/')

output principalId string = cloudbrew2026.identity.principalId

output AZURE_CONTAINER_REGISTRY_ENDPOINT string = cloudbrew2026_acr.properties.loginServer

output AZURE_CONTAINER_REGISTRY_NAME string = cloudbrew2026_acr_outputs_name

output AZURE_CONTAINER_REGISTRY_MANAGED_IDENTITY_ID string = cloudbrew2026.identity.principalId

output APPLICATION_INSIGHTS_CONNECTION_STRING string = cloudbrew2026_ai.properties.ConnectionString