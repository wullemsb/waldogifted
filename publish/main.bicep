targetScope = 'subscription'

param resourceGroupName string

param location string

param principalId string

param foundry_account_name string

resource rg 'Microsoft.Resources/resourceGroups@2023-07-01' = {
  name: resourceGroupName
  location: location
}

module aca_acr 'aca-acr/aca-acr.bicep' = {
  name: 'aca-acr'
  scope: rg
  params: {
    location: location
  }
}

module aca 'aca/aca.bicep' = {
  name: 'aca'
  scope: rg
  params: {
    location: location
    aca_acr_outputs_name: aca_acr.outputs.name
    userPrincipalId: principalId
  }
}

module appinsights 'appinsights/appinsights.bicep' = {
  name: 'appinsights'
  scope: rg
  params: {
    location: location
  }
}

module foundry 'foundry/foundry.bicep' = {
  name: 'foundry'
  scope: rg
  params: {
    location: location
    foundry_account_name: foundry_account_name
  }
}

module cloudbrew2026 'cloudbrew2026/cloudbrew2026.bicep' = {
  name: 'cloudbrew2026'
  scope: rg
  params: {
    location: location
    foundry_account_name: foundry_account_name
    cloudbrew2026_acr_outputs_name: cloudbrew2026_acr.outputs.name
    userPrincipalId: principalId
  }
}

module cloudbrew2026_acr 'cloudbrew2026-acr/cloudbrew2026-acr.bicep' = {
  name: 'cloudbrew2026-acr'
  scope: rg
  params: {
    location: location
  }
}

module hostedagent_identity 'hostedagent-identity/hostedagent-identity.bicep' = {
  name: 'hostedagent-identity'
  scope: rg
  params: {
    location: location
  }
}

module hostedagent_roles_foundry 'hostedagent-roles-foundry/hostedagent-roles-foundry.bicep' = {
  name: 'hostedagent-roles-foundry'
  scope: rg
  params: {
    location: location
    foundry_account_name: foundry_account_name
    principalId: hostedagent_identity.outputs.principalId
  }
}

module apiservice_identity 'apiservice-identity/apiservice-identity.bicep' = {
  name: 'apiservice-identity'
  scope: rg
  params: {
    location: location
  }
}

module apiservice_roles_foundry 'apiservice-roles-foundry/apiservice-roles-foundry.bicep' = {
  name: 'apiservice-roles-foundry'
  scope: rg
  params: {
    location: location
    foundry_account_name: foundry_account_name
    principalId: apiservice_identity.outputs.principalId
  }
}

output aca_AZURE_CONTAINER_APPS_ENVIRONMENT_DEFAULT_DOMAIN string = aca.outputs.AZURE_CONTAINER_APPS_ENVIRONMENT_DEFAULT_DOMAIN

output aca_AZURE_CONTAINER_APPS_ENVIRONMENT_ID string = aca.outputs.AZURE_CONTAINER_APPS_ENVIRONMENT_ID

output aca_AZURE_CONTAINER_REGISTRY_ENDPOINT string = aca.outputs.AZURE_CONTAINER_REGISTRY_ENDPOINT

output aca_AZURE_CONTAINER_REGISTRY_MANAGED_IDENTITY_ID string = aca.outputs.AZURE_CONTAINER_REGISTRY_MANAGED_IDENTITY_ID

output apiservice_identity_id string = apiservice_identity.outputs.id

output cloudbrew2026_endpoint string = cloudbrew2026.outputs.endpoint

output cloudbrew2026_APPLICATION_INSIGHTS_CONNECTION_STRING string = cloudbrew2026.outputs.APPLICATION_INSIGHTS_CONNECTION_STRING

output appinsights_appInsightsConnectionString string = appinsights.outputs.appInsightsConnectionString

output apiservice_identity_clientId string = apiservice_identity.outputs.clientId