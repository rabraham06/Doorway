// Doorway on Azure: the API on App Service, Azure Database for PostgreSQL, and Application Insights with alerts.
// Deployed into one resource group (rg-doorway) by .github/workflows/api.yml:
//   az deployment group create -g rg-doorway -f infra/main.bicep -p appKey=<secret>
// The database has no password: the web app signs in with its managed identity (Microsoft Entra ID).

@description('Region for the resources. West US 3, not the resource group\'s North Central US: the student subscription has no App Service quota (F1 or B1) there.')
param location string = 'westus3'

@description('Region for Postgres. For this student subscription, Burstable B1ms failed in West US 3 (SkuNotAvailable) and North Central US (RegionalAllocationFailed).')
param postgresLocation string = 'canadacentral'

@description('F1 is free (60 CPU minutes a day, sleeps when idle). B1 is about $13 a month and stays awake.')
@allowed(['F1', 'B1'])
param appServiceSku string = 'F1'

@description('The key the Android app sends with walk-log uploads.')
@secure()
param appKey string

@description('Where monitoring alerts are emailed (repository variable ALERT_EMAIL). Empty: alerts only show in the portal.')
param alertEmail string = ''

@description('Run Application Insights\' paid availability test (about $13 a month). Off: GitHub Actions checks the site instead.')
param availabilityTest bool = false

var suffix = uniqueString(resourceGroup().id)
var webAppName = 'doorway-${suffix}'
// The region is in the name: a failed server keeps its name in the old region, so moving regions needs a new name.
var postgresName = 'doorway-pg-${postgresLocation}-${suffix}'
var databaseName = 'doorway'
var alwaysAwake = appServiceSku != 'F1'

resource logs 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: 'doorway-logs-${suffix}'
  location: location
  properties: {
    sku: { name: 'PerGB2018' }
    retentionInDays: 30
    workspaceCapping: { dailyQuotaGb: 1 }   // a runaway log loop can't run up a bill
  }
}

resource insights 'Microsoft.Insights/components@2020-02-02' = {
  name: 'doorway-insights-${suffix}'
  location: location
  kind: 'web'
  properties: {
    Application_Type: 'web'
    WorkspaceResourceId: logs.id
  }
}

resource plan 'Microsoft.Web/serverfarms@2024-04-01' = {
  name: 'doorway-plan-${suffix}'
  location: location
  kind: 'linux'
  sku: { name: appServiceSku }
  properties: { reserved: true }   // Linux
}

resource web 'Microsoft.Web/sites@2024-04-01' = {
  name: webAppName
  location: location
  kind: 'app,linux'
  identity: { type: 'SystemAssigned' }
  properties: {
    serverFarmId: plan.id
    httpsOnly: true
    siteConfig: {
      linuxFxVersion: 'DOTNETCORE|10.0'
      appCommandLine: 'dotnet Doorway.Api.dll'
      alwaysOn: alwaysAwake
      healthCheckPath: alwaysAwake ? '/healthz' : null
      ftpsState: 'Disabled'
      minTlsVersion: '1.2'
      http20Enabled: true
      appSettings: [
        { name: 'ASPNETCORE_ENVIRONMENT', value: 'Production' }
        { name: 'ConnectionStrings__Doorway', value: 'Host=${postgres.properties.fullyQualifiedDomainName};Database=${databaseName};Username=${webAppName};Ssl Mode=Require' }
        { name: 'Database__UseEntraAuth', value: 'true' }
        { name: 'Database__MigrateOnStartup', value: 'true' }
        { name: 'Database__SeedFrom', value: 'data' }
        { name: 'Doorway__AppKey', value: appKey }
        { name: 'APPLICATIONINSIGHTS_CONNECTION_STRING', value: insights.properties.ConnectionString }
      ]
    }
  }
}

resource postgres 'Microsoft.DBforPostgreSQL/flexibleServers@2024-08-01' = {
  name: postgresName
  location: postgresLocation
  sku: { name: 'Standard_B1ms', tier: 'Burstable' }   // free for 12 months with Azure for Students
  properties: {
    version: '16'
    storage: { storageSizeGB: 32, autoGrow: 'Disabled' }
    backup: { backupRetentionDays: 7, geoRedundantBackup: 'Disabled' }
    highAvailability: { mode: 'Disabled' }
    authConfig: {
      activeDirectoryAuth: 'Enabled'
      passwordAuth: 'Disabled'
      tenantId: subscription().tenantId
    }
  }
}

// Room search uses pg_trgm; Azure only lets a database create extensions listed here.
resource extensions 'Microsoft.DBforPostgreSQL/flexibleServers/configurations@2024-08-01' = {
  parent: postgres
  name: 'azure.extensions'
  properties: { value: 'PG_TRGM', source: 'user-override' }
}

resource database 'Microsoft.DBforPostgreSQL/flexibleServers/databases@2024-08-01' = {
  parent: postgres
  name: databaseName
  dependsOn: [extensions]
  properties: { charset: 'UTF8', collation: 'en_US.utf8' }
}

// Only Azure services (the web app) can reach the server; nothing on the open internet.
// The server takes one change at a time (ServerIsBusy otherwise), so its children run in a chain:
// extensions, database, firewall rule, administrator.
resource allowAzure 'Microsoft.DBforPostgreSQL/flexibleServers/firewallRules@2024-08-01' = {
  parent: postgres
  name: 'AllowAzureServices'
  dependsOn: [database]
  properties: { startIpAddress: '0.0.0.0', endIpAddress: '0.0.0.0' }
}

// The web app's managed identity is the database's Entra administrator: it runs the migrations at start-up.
module webAdmin 'modules/postgres-admin.bicep' = {
  name: 'postgres-admin'
  dependsOn: [allowAzure]
  params: {
    postgresName: postgres.name
    principalId: web.identity.principalId
    principalName: webAppName
  }
}

// Availability test on /healthz, and alerts for downtime and server errors.
module monitoring 'modules/monitoring.bicep' = {
  name: 'monitoring'
  params: {
    location: location
    suffix: suffix
    insightsId: insights.id
    webAppId: web.id
    url: 'https://${web.properties.defaultHostName}'
    alertEmail: alertEmail
    availabilityTest: availabilityTest
  }
}

output webAppName string = web.name
output url string = 'https://${web.properties.defaultHostName}'
output postgresServer string = postgres.properties.fullyQualifiedDomainName
