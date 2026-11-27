@description('The AZD environment name.')
@minLength(1)
param environmentName string

@description('Azure region for Evil Helpdesk resources.')
@minLength(1)
param location string

@description('MCP bearer token supplied through a protected AZD environment secret.')
@secure()
@minLength(1)
param mcpToken string

@description('Operator credential supplied through a protected AZD environment secret.')
@secure()
@minLength(1)
param operatorCredential string

var normalizedEnvironmentName = toLower(environmentName)
var resourceToken = uniqueString(subscription().subscriptionId, resourceGroup().id)
var shortEnvironmentName = take(normalizedEnvironmentName, 12)
var resourceTags = {
  'azd-env-name': environmentName
  project: 'mcp-demos'
  demo: '05'
}
var appServicePlanName = 'asp-evil-helpdesk-${take(normalizedEnvironmentName, 5)}-${resourceToken}'
var webAppName = 'app-evil-helpdesk-${shortEnvironmentName}-${resourceToken}'
var applicationInsightsName = 'appi-evilhelpdesk-${shortEnvironmentName}-${resourceToken}'
var logAnalyticsWorkspaceName = 'log-evilhelpdesk-${shortEnvironmentName}-${resourceToken}'
var monitoringMetricsPublisherRoleId = '3913510d-42f4-4e42-8a64-420c390055eb'

resource logAnalytics 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: logAnalyticsWorkspaceName
  location: location
  properties: {
    retentionInDays: 30
    sku: {
      name: 'PerGB2018'
    }
  }
  tags: resourceTags
}

resource applicationInsights 'Microsoft.Insights/components@2020-02-02' = {
  name: applicationInsightsName
  location: location
  kind: 'web'
  properties: {
    Application_Type: 'web'
    DisableLocalAuth: true
    WorkspaceResourceId: logAnalytics.id
  }
  tags: resourceTags
}

resource appServicePlan 'Microsoft.Web/serverfarms@2024-04-01' = {
  name: appServicePlanName
  location: location
  kind: 'linux'
  sku: {
    name: 'B1'
    tier: 'Basic'
    capacity: 1
  }
  properties: {
    reserved: true
  }
  tags: resourceTags
}

resource webApp 'Microsoft.Web/sites@2024-04-01' = {
  name: webAppName
  location: location
  kind: 'app,linux'
  identity: {
    type: 'SystemAssigned'
  }
  properties: {
    httpsOnly: true
    serverFarmId: appServicePlan.id
    siteConfig: {
      alwaysOn: true
      ftpsState: 'Disabled'
      healthCheckPath: '/health'
      http20Enabled: true
      linuxFxVersion: 'DOTNETCORE|10.0'
      minTlsVersion: '1.2'
    }
  }
  tags: union(resourceTags, {
    'azd-service-name': 'evil-helpdesk'
  })
}

resource webAppSettings 'Microsoft.Web/sites/config@2024-04-01' = {
  parent: webApp
  name: 'appsettings'
  properties: {
    AllowedHosts: webApp.properties.defaultHostName
    APPLICATIONINSIGHTS_CONNECTION_STRING: applicationInsights.properties.ConnectionString
    APPLICATIONINSIGHTS_AUTHENTICATION_STRING: 'Authorization=AAD'
    DemoSecurity__McpToken: mcpToken
    DemoSecurity__OperatorCredential: operatorCredential
  }
}

resource webAppMonitoringRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(applicationInsights.id, webApp.id, monitoringMetricsPublisherRoleId)
  scope: applicationInsights
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', monitoringMetricsPublisherRoleId)
    principalId: webApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

output effectiveHostname string = webApp.properties.defaultHostName
output dashboardUrl string = 'https://${webApp.properties.defaultHostName}/demo'
output mcpEndpoint string = 'https://${webApp.properties.defaultHostName}/mcp'
