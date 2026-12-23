using 'main.bicep'

param healthModelName = 'waldogifted-health'
param location = 'germanywestcentral'
param logAnalyticsWorkspaceId = '/subscriptions/12185b91-c332-411b-976a-a685bdece256/resourceGroups/Cloudbrew2023/providers/Microsoft.OperationalInsights/workspaces/cloudbrew2026-resource-logs'
param foundryAccountId = '/subscriptions/12185b91-c332-411b-976a-a685bdece256/resourceGroups/Cloudbrew2023/providers/Microsoft.CognitiveServices/accounts/cloudbrew2026-resource'
param foundryHost = 'cloudbrew2026-resource.services.ai.azure.com'
// The deployed Container Apps send telemetry to another App Insights (appinsights-w5v7lrrhxwmn4).
// Set these only when the model should also follow that deployment.
param webfrontendContainerAppId = ''
param apiserviceContainerAppId = ''
