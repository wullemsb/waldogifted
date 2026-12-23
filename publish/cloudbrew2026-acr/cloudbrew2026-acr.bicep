@description('The location for the resource(s) to be deployed.')
param location string = resourceGroup().location

resource cloudbrew2026_acr 'Microsoft.ContainerRegistry/registries@2025-04-01' = {
  name: take('cloudbrew2026acr${uniqueString(resourceGroup().id)}', 50)
  location: location
  sku: {
    name: 'Basic'
  }
  tags: {
    'aspire-resource-name': 'cloudbrew2026-acr'
  }
}

output name string = cloudbrew2026_acr.name

output loginServer string = cloudbrew2026_acr.properties.loginServer

output id string = cloudbrew2026_acr.id