@description('The location for the resource(s) to be deployed.')
param location string = resourceGroup().location

param aca_outputs_azure_container_apps_environment_default_domain string

param aca_outputs_azure_container_apps_environment_id string

param apiservice_containerimage string

param apiservice_identity_outputs_id string

param apiservice_containerport string

param cloudbrew2026_outputs_endpoint string

param cloudbrew2026_outputs_application_insights_connection_string string

param appinsights_outputs_appinsightsconnectionstring string

param apiservice_identity_outputs_clientid string

param aca_outputs_azure_container_registry_endpoint string

param aca_outputs_azure_container_registry_managed_identity_id string

resource apiservice 'Microsoft.App/containerApps@2025-10-02-preview' = {
  name: 'apiservice'
  location: location
  properties: {
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: {
        external: false
        targetPort: int(apiservice_containerport)
        transport: 'http'
      }
      registries: [
        {
          server: aca_outputs_azure_container_registry_endpoint
          identity: aca_outputs_azure_container_registry_managed_identity_id
        }
      ]
      runtime: {
        dotnet: {
          autoConfigureDataProtection: true
        }
      }
    }
    environmentId: aca_outputs_azure_container_apps_environment_id
    template: {
      containers: [
        {
          image: apiservice_containerimage
          name: 'apiservice'
          env: [
            {
              name: 'OTEL_DOTNET_EXPERIMENTAL_OTLP_RETRY'
              value: 'in_memory'
            }
            {
              name: 'ASPNETCORE_FORWARDEDHEADERS_ENABLED'
              value: 'true'
            }
            {
              name: 'HTTP_PORTS'
              value: apiservice_containerport
            }
            {
              name: 'Agent__Runtime'
              value: 'Local'
            }
            {
              name: 'Model__Deployment'
              value: 'gpt-6-luna'
            }
            {
              name: 'Model__FoundryEndpoint'
              value: 'https://cloudbrew2026-resource.services.ai.azure.com/openai/v1'
            }
            {
              name: 'Model__FoundryProjectEndpoint'
              value: 'https://cloudbrew2026-resource.services.ai.azure.com/api/projects/cloudbrew2026'
            }
            {
              name: 'Model__GatewayEndpoint'
              value: 'https://demo-ai-ga-i4x4outul5kve.swedencentral-01.ai.gateway.azure.com/default/models/openai/v1'
            }
            {
              name: 'Model__GatewayModelAlias'
              value: 'cloudbrew2026-resource/gpt-6-luna'
            }
            {
              name: 'Model__GatewayThrottledModelAlias'
              value: 'cloudbrew2026-resource/gpt-6-luna-limited'
            }
            {
              name: 'Model__Route'
              value: 'Gateway'
            }
            {
              name: 'Model__UseFoundryPromptAgents'
              value: 'false'
            }
            {
              name: 'Faults__SlowAgentDelayMs'
              value: '8000'
            }
            {
              name: 'Faults__UseThrottledGatewayAlias'
              value: 'false'
            }
            {
              name: 'ConnectionStrings__cloudbrew2026'
              value: 'Endpoint=${cloudbrew2026_outputs_endpoint}'
            }
            {
              name: 'CLOUDBREW2026_URI'
              value: cloudbrew2026_outputs_endpoint
            }
            {
              name: 'CLOUDBREW2026_CONNECTIONSTRING'
              value: 'Endpoint=${cloudbrew2026_outputs_endpoint}'
            }
            {
              name: 'CLOUDBREW2026_APPLICATIONINSIGHTSCONNECTIONSTRING'
              value: cloudbrew2026_outputs_application_insights_connection_string
            }
            {
              name: 'APPLICATIONINSIGHTS_CONNECTION_STRING'
              value: appinsights_outputs_appinsightsconnectionstring
            }
            {
              name: 'AZURE_CLIENT_ID'
              value: apiservice_identity_outputs_clientid
            }
            {
              name: 'AZURE_TOKEN_CREDENTIALS'
              value: 'ManagedIdentityCredential'
            }
          ]
        }
      ]
      scale: {
        minReplicas: 1
      }
    }
  }
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${apiservice_identity_outputs_id}': { }
      '${aca_outputs_azure_container_registry_managed_identity_id}': { }
    }
  }
}