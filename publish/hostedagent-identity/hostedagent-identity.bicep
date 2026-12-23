@description('The location for the resource(s) to be deployed.')
param location string = resourceGroup().location

resource hostedagent_identity 'Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30' = {
  name: take('hostedagent_identity-${uniqueString(resourceGroup().id)}', 128)
  location: location
}

output id string = hostedagent_identity.id

output clientId string = hostedagent_identity.properties.clientId

output principalId string = hostedagent_identity.properties.principalId

output principalName string = hostedagent_identity.name

output name string = hostedagent_identity.name