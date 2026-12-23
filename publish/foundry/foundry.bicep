@description('The location for the resource(s) to be deployed.')
param location string = resourceGroup().location

param foundry_account_name string

resource foundry 'Microsoft.CognitiveServices/accounts@2025-09-01' existing = {
  name: foundry_account_name
}

resource foundry_caphost 'Microsoft.CognitiveServices/accounts/capabilityHosts@2025-10-01-preview' = {
  name: 'foundry-caphost'
  properties: {
    capabilityHostKind: 'Agents'
    enablePublicHostingEnvironment: true
  }
  parent: foundry
}

output aiFoundryApiEndpoint string = foundry.properties.endpoints['AI Foundry API']

output endpoint string = foundry.properties.endpoint

output name string = foundry.name

output id string = foundry.id