// Infrastructure for CryptoManager.Net (API + Blazor WASM UI + SQL database)
// Deploy at resource group scope: rg-cryptomanager-dev-chc must already exist.
targetScope = 'resourceGroup'

@description('Base workload name used to build all resource names')
param baseName string = 'cryptomanager'

@description('Environment short name (e.g. dev, test, prod)')
param environment string = 'dev'

@description('Fixed suffix used across all resource names in this workload')
param suffix string = 'chc'

@description('Azure region for all resources')
param location string = 'switzerlandnorth'

@description('SQL Server administrator login name')
param sqlAdminLogin string = 'sqladmin'

@description('SQL Server administrator password')
@secure()
param sqlAdminPassword string

@description('Secret used to sign JWT access/refresh tokens (e.g. output of: openssl rand -base64 32)')
@secure()
param jwtSecret string

@description('API key for OpenExchangeRates (optional, leave empty if not used yet)')
@secure()
param openExchangeRatesApiKey string = ''

@description('Extra allowed CORS origin(s), semicolon separated (e.g. https://localhost:7088 for local UI development). The deployed UI URL is always allowed automatically.')
param additionalCorsOrigin string = ''

@description('Telegram bot token for alerting (optional, leave empty to disable - see doc/Production-Readiness.md)')
@secure()
param telegramBotToken string = ''

@description('Telegram chat id to send alerts to (optional, leave empty to disable)')
param telegramChatId string = ''

@description('SendGrid API key for registration-confirmation/password-reset emails (optional, leave empty to disable - see doc/Auth-Email-Confirmation-And-Password-Reset.md)')
@secure()
param sendGridApiKey string = ''

@description('App Service Plan SKU name (e.g. F1 for dev, B1 for prod - B1+ required for Always On)')
param appServicePlanSkuName string = 'F1'

@description('App Service Plan SKU tier (Free/Basic/...)')
param appServicePlanSkuTier string = 'Free'

@description('Whether the web apps stay warm instead of unloading when idle - not available on the Free (F1) tier, required for 24/7 real-money operation (see doc/Production-Readiness.md)')
param alwaysOn bool = false

@description('SQL serverless auto-pause delay in minutes, or -1 to disable auto-pause entirely (recommended for prod - see doc/Production-Readiness.md)')
param sqlAutoPauseDelay int = 60

@description('Whether to use the Azure SQL free-limit offer (max. 1 per subscription) - should be false for prod so dev keeps the free tier uncontested')
param sqlUseFreeLimit bool = true

// ---------------------------------------------------------------------------
// Names
// ---------------------------------------------------------------------------
var planName = 'plan-${baseName}-${environment}-${suffix}'
var apiAppName = 'app-${baseName}-api-${environment}-${suffix}'
var uiAppName = 'app-${baseName}-ui-${environment}-${suffix}'
var sqlServerName = 'sql-${baseName}-${environment}-${suffix}'
var sqlDbName = 'sqldb-${baseName}-${environment}-${suffix}'
var keyVaultName = 'kv-${baseName}-${environment}-${suffix}'
var logAnalyticsName = 'log-${baseName}-${environment}-${suffix}'
var appInsightsName = 'appi-${baseName}-${environment}-${suffix}'
var keyVaultSecretsUserRoleId = '4633458b-17de-408a-b874-0445c86b69e6'

// ---------------------------------------------------------------------------
// Monitoring
// ---------------------------------------------------------------------------
resource logAnalytics 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: logAnalyticsName
  location: location
  properties: {
    sku: {
      name: 'PerGB2018'
    }
    retentionInDays: 30
  }
}

resource appInsights 'Microsoft.Insights/components@2020-02-02' = {
  name: appInsightsName
  location: location
  kind: 'web'
  properties: {
    Application_Type: 'web'
    WorkspaceResourceId: logAnalytics.id
    IngestionMode: 'LogAnalytics'
  }
}

// ---------------------------------------------------------------------------
// Key Vault (RBAC authorization, secrets referenced from App Service via
// Key Vault references + system-assigned managed identity)
// ---------------------------------------------------------------------------
resource keyVault 'Microsoft.KeyVault/vaults@2023-07-01' = {
  name: keyVaultName
  location: location
  properties: {
    sku: {
      family: 'A'
      name: 'standard'
    }
    tenantId: subscription().tenantId
    enableRbacAuthorization: true
    enableSoftDelete: true
    softDeleteRetentionInDays: 7
    publicNetworkAccess: 'Enabled'
  }
}

resource sqlAdminPasswordSecret 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = {
  parent: keyVault
  name: 'SqlAdminPassword'
  properties: {
    value: sqlAdminPassword
  }
}

resource jwtSecretSecret 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = {
  parent: keyVault
  name: 'JwtSecret'
  properties: {
    value: jwtSecret
  }
}

resource openExchangeRatesSecret 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = {
  parent: keyVault
  name: 'OpenExchangeRatesApiKey'
  properties: {
    value: openExchangeRatesApiKey
  }
}

resource telegramBotTokenSecret 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = {
  parent: keyVault
  name: 'TelegramBotToken'
  properties: {
    value: telegramBotToken
  }
}

resource sendGridApiKeySecret 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = {
  parent: keyVault
  name: 'SendGridApiKey'
  properties: {
    value: sendGridApiKey
  }
}

resource sqlConnectionStringSecret 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = {
  parent: keyVault
  name: 'SqlConnectionString'
  properties: {
    value: 'Server=tcp:${sqlServer.properties.fullyQualifiedDomainName},1433;Initial Catalog=${sqlDbName};Persist Security Info=False;User ID=${sqlAdminLogin};Password=${sqlAdminPassword};MultipleActiveResultSets=False;Encrypt=True;TrustServerCertificate=False;Connection Timeout=30;'
  }
}

// ---------------------------------------------------------------------------
// SQL Server + free-tier serverless database
// Note: Azure allows only one "free limit" database per subscription.
// ---------------------------------------------------------------------------
resource sqlServer 'Microsoft.Sql/servers@2023-08-01-preview' = {
  name: sqlServerName
  location: location
  properties: {
    administratorLogin: sqlAdminLogin
    administratorLoginPassword: sqlAdminPassword
    minimalTlsVersion: '1.2'
    publicNetworkAccess: 'Enabled'
  }
}

resource sqlFirewallAllowAzure 'Microsoft.Sql/servers/firewallRules@2023-08-01-preview' = {
  parent: sqlServer
  name: 'AllowAllWindowsAzureIps'
  properties: {
    startIpAddress: '0.0.0.0'
    endIpAddress: '0.0.0.0'
  }
}

resource sqlDatabase 'Microsoft.Sql/servers/databases@2023-08-01-preview' = {
  parent: sqlServer
  name: sqlDbName
  location: location
  sku: {
    name: 'GP_S_Gen5'
    tier: 'GeneralPurpose'
    family: 'Gen5'
    capacity: 2
  }
  properties: union({
    autoPauseDelay: sqlAutoPauseDelay
    minCapacity: json('0.5')
    useFreeLimit: sqlUseFreeLimit
    maxSizeBytes: 34359738368
    zoneRedundant: false
  }, sqlUseFreeLimit ? { freeLimitExhaustionBehavior: 'AutoPause' } : {})
}

// ---------------------------------------------------------------------------
// App Service Plan (Free F1 by default for dev, Windows, shared by both web apps -
// pass appServicePlanSkuName='B1'/appServicePlanSkuTier='Basic'/alwaysOn=true for prod)
// ---------------------------------------------------------------------------
resource appServicePlan 'Microsoft.Web/serverfarms@2023-12-01' = {
  name: planName
  location: location
  kind: 'app'
  sku: {
    name: appServicePlanSkuName
    tier: appServicePlanSkuTier
    size: appServicePlanSkuName
    family: toUpper(substring(appServicePlanSkuName, 0, 1))
    capacity: 1
  }
  properties: {
    reserved: false
  }
}

// ---------------------------------------------------------------------------
// API Web App (CryptoManager.Net / ASP.NET Core)
// ---------------------------------------------------------------------------
resource apiApp 'Microsoft.Web/sites@2023-12-01' = {
  name: apiAppName
  location: location
  kind: 'app'
  identity: {
    type: 'SystemAssigned'
  }
  properties: {
    serverFarmId: appServicePlan.id
    httpsOnly: true
    siteConfig: {
      netFrameworkVersion: 'v10.0'
      alwaysOn: alwaysOn // not available on the Free (F1) tier - defaults to false, pass true for prod
      ftpsState: 'Disabled'
      minTlsVersion: '1.2'
      appSettings: [
        {
          name: 'ASPNETCORE_ENVIRONMENT'
          value: 'Production'
        }
        {
          name: 'ConnectionStrings__Tracker'
          value: '@Microsoft.KeyVault(SecretUri=${sqlConnectionStringSecret.properties.secretUri})'
        }
        {
          name: 'JwtSecret'
          value: '@Microsoft.KeyVault(SecretUri=${jwtSecretSecret.properties.secretUri})'
        }
        {
          name: 'Keys__OpenExchangeRates'
          value: '@Microsoft.KeyVault(SecretUri=${openExchangeRatesSecret.properties.secretUri})'
        }
        {
          name: 'CorsOrigins'
          value: empty(additionalCorsOrigin) ? 'https://${uiApp.properties.defaultHostName}' : 'https://${uiApp.properties.defaultHostName};${additionalCorsOrigin}'
        }
        {
          name: 'APPLICATIONINSIGHTS_CONNECTION_STRING'
          value: appInsights.properties.ConnectionString
        }
        {
          name: 'Telegram__BotToken'
          value: '@Microsoft.KeyVault(SecretUri=${telegramBotTokenSecret.properties.secretUri})'
        }
        {
          name: 'Telegram__ChatId'
          value: telegramChatId
        }
        {
          name: 'Email__SendGridApiKey'
          value: '@Microsoft.KeyVault(SecretUri=${sendGridApiKeySecret.properties.secretUri})'
        }
      ]
    }
  }
}

// ---------------------------------------------------------------------------
// UI Web App (CryptoManager.Net.UI / Blazor WebAssembly static files)
// ---------------------------------------------------------------------------
resource uiApp 'Microsoft.Web/sites@2023-12-01' = {
  name: uiAppName
  location: location
  kind: 'app'
  properties: {
    serverFarmId: appServicePlan.id
    httpsOnly: true
    siteConfig: {
      alwaysOn: alwaysOn // not available on the Free (F1) tier - defaults to false, pass true for prod
      ftpsState: 'Disabled'
      minTlsVersion: '1.2'
      defaultDocuments: [
        'index.html'
      ]
    }
  }
}

// ---------------------------------------------------------------------------
// Grant the API app's managed identity read access to Key Vault secrets
// ---------------------------------------------------------------------------
resource kvRoleAssignment 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(keyVault.id, apiApp.id, keyVaultSecretsUserRoleId)
  scope: keyVault
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', keyVaultSecretsUserRoleId)
    principalId: apiApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

// ---------------------------------------------------------------------------
// Outputs
// ---------------------------------------------------------------------------
output apiAppName string = apiApp.name
output apiAppUrl string = 'https://${apiApp.properties.defaultHostName}'
output uiAppName string = uiApp.name
output uiAppUrl string = 'https://${uiApp.properties.defaultHostName}'
output sqlServerFqdn string = sqlServer.properties.fullyQualifiedDomainName
output sqlDatabaseName string = sqlDatabase.name
output keyVaultName string = keyVault.name
output appInsightsConnectionString string = appInsights.properties.ConnectionString
