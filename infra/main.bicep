targetScope = 'resourceGroup'

@description('Short lowercase alphanumeric workload name.')
@minLength(3)
@maxLength(10)
param prefix string = 'recon'
param location string = resourceGroup().location
param tenantId string = tenant().tenantId
param apiClientId string
param spaClientId string
@description('Object ID of the Entra principal administering Azure SQL, including pipeline migration access.')
param sqlAdminObjectId string
param sqlAdminName string
param alertEmail string

var suffix = uniqueString(resourceGroup().id)
var base = '${prefix}-${suffix}'
var tags = { workload: 'recon-platform' }
var sqlDb = 'Recon'
var sqlConnection = 'Server=tcp:${sql.properties.fullyQualifiedDomainName},1433;Database=${sqlDb};Encrypt=True;Authentication=Active Directory Managed Identity;User Id=${apiIdentity.properties.clientId};'
var roleIds = {
  blobOwner: 'b7e6dc6d-f1e8-4753-8033-0f276bb0955b'
  blobContributor: 'ba92f5b4-2d11-453d-a403-e96b0029c9fe'
  queueContributor: '974c5e8b-45b9-4653-ba55-5f855dd0fb88'
  accountContributor: '17d1049b-9a84-46fb-8f53-869881c3d3ab'
  sender: '69a216fc-b8fb-44d8-bc22-1f3c2cd27a39'
  receiver: '4f6d3b9b-027b-4f4c-9142-0e5a2a2247e0'
  secretsUser: '4633458b-17de-408a-b874-0445c86b69e6'
}

resource workspace 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: '${base}-logs'
  location: location
  tags: tags
  properties: {
    sku: { name: 'PerGB2018' }
    retentionInDays: 30
    workspaceCapping: { dailyQuotaGb: json('0.1') }
  }
}

resource insights 'Microsoft.Insights/components@2020-02-02' = {
  name: '${base}-insights'
  location: location
  tags: tags
  kind: 'web'
  properties: {
    Application_Type: 'web'
    WorkspaceResourceId: workspace.id
  }
}

resource storage 'Microsoft.Storage/storageAccounts@2023-05-01' = {
  name: '${prefix}${suffix}'
  location: location
  tags: tags
  kind: 'StorageV2'
  sku: { name: 'Standard_LRS' }
  properties: {
    accessTier: 'Hot'
    allowBlobPublicAccess: false
    allowSharedKeyAccess: false
    supportsHttpsTrafficOnly: true
    minimumTlsVersion: 'TLS1_2'
  }
}

resource blobService 'Microsoft.Storage/storageAccounts/blobServices@2023-05-01' = {
  parent: storage
  name: 'default'
  properties: { deleteRetentionPolicy: { enabled: true, days: 7 } }
}

resource inbox 'Microsoft.Storage/storageAccounts/blobServices/containers@2023-05-01' = {
  parent: blobService
  name: 'inbox'
  properties: { publicAccess: 'None' }
}

resource bus 'Microsoft.ServiceBus/namespaces@2024-01-01' = {
  name: '${base}-bus'
  location: location
  tags: tags
  sku: { name: 'Standard', tier: 'Standard' }
  properties: {
    disableLocalAuth: true
    minimumTlsVersion: '1.2'
  }
}

resource queue 'Microsoft.ServiceBus/namespaces/queues@2024-01-01' = {
  parent: bus
  name: 'ingestion'
  properties: {
    lockDuration: 'PT1M'
    maxDeliveryCount: 5
    defaultMessageTimeToLive: 'P7D'
    deadLetteringOnMessageExpiration: true
    maxSizeInMegabytes: 1024
  }
}

resource sql 'Microsoft.Sql/servers@2023-08-01' = {
  name: '${base}-sql'
  location: location
  tags: tags
  properties: {
    version: '12.0'
    minimalTlsVersion: '1.2'
    publicNetworkAccess: 'Enabled'
    administrators: {
      administratorType: 'ActiveDirectory'
      login: sqlAdminName
      sid: sqlAdminObjectId
      tenantId: tenantId
      azureADOnlyAuthentication: true
    }
  }
}

// The sample uses the shared App Service plan's public egress. Azure SQL still requires Entra authentication.
resource azureServices 'Microsoft.Sql/servers/firewallRules@2023-08-01' = {
  parent: sql
  name: 'AllowAzureServices'
  properties: { startIpAddress: '0.0.0.0', endIpAddress: '0.0.0.0' }
}

resource database 'Microsoft.Sql/servers/databases@2023-08-01' = {
  parent: sql
  name: sqlDb
  location: location
  tags: tags
  sku: { name: 'S0', tier: 'Standard' }
  properties: { maxSizeBytes: 21474836480, requestedBackupStorageRedundancy: 'Local' }
}

resource vault 'Microsoft.KeyVault/vaults@2023-07-01' = {
  name: '${base}-kv'
  location: location
  tags: tags
  properties: {
    tenantId: tenantId
    sku: { family: 'A', name: 'standard' }
    enableRbacAuthorization: true
    enableSoftDelete: true
    softDeleteRetentionInDays: 7
  }
}

resource sqlSetting 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = {
  parent: vault
  name: 'recon-sql'
  properties: { value: sqlConnection }
}

resource plan 'Microsoft.Web/serverfarms@2023-12-01' = {
  name: '${base}-plan'
  location: location
  tags: tags
  kind: 'linux'
  sku: { name: 'S1', tier: 'Standard', capacity: 1 }
  properties: { reserved: true }
}

resource apiIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: '${base}-api-id'
  location: location
  tags: tags
}

resource api 'Microsoft.Web/sites@2023-12-01' = {
  name: '${base}-api'
  location: location
  tags: tags
  kind: 'app,linux'
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${apiIdentity.id}': {} }
  }
  properties: {
    serverFarmId: plan.id
    httpsOnly: true
    keyVaultReferenceIdentity: apiIdentity.id
    siteConfig: {
      alwaysOn: true
      minTlsVersion: '1.2'
      linuxFxVersion: 'DOTNETCORE|10.0'
      healthCheckPath: '/health'
      appSettings: [
        { name: 'ASPNETCORE_ENVIRONMENT', value: 'Production' }
        {
          name: 'ConnectionStrings__Recon'
          value: '@Microsoft.KeyVault(SecretUri=${vault.properties.vaultUri}secrets/${sqlSetting.name})'
        }
        { name: 'Identity__ClientId', value: apiIdentity.properties.clientId }
        { name: 'Entra__TenantId', value: tenantId }
        { name: 'Entra__ClientId', value: apiClientId }
        { name: 'Entra__SpaClientId', value: spaClientId }
        { name: 'Bus__Namespace', value: '${bus.name}.servicebus.windows.net' }
        { name: 'Storage__Uri', value: storage.properties.primaryEndpoints.blob }
        { name: 'APPLICATIONINSIGHTS_CONNECTION_STRING', value: insights.properties.ConnectionString }
        { name: 'WEBSITE_RUN_FROM_PACKAGE', value: '1' }
      ]
    }
  }
}

resource worker 'Microsoft.Web/sites@2023-12-01' = {
  name: '${base}-ingest'
  location: location
  tags: tags
  kind: 'functionapp,linux'
  identity: { type: 'SystemAssigned' }
  properties: {
    serverFarmId: plan.id
    httpsOnly: true
    siteConfig: {
      alwaysOn: true
      minTlsVersion: '1.2'
      linuxFxVersion: 'DOTNET-ISOLATED|10.0'
      appSettings: [
        { name: 'FUNCTIONS_EXTENSION_VERSION', value: '~4' }
        { name: 'FUNCTIONS_WORKER_RUNTIME', value: 'dotnet-isolated' }
        { name: 'AzureWebJobsStorage__accountName', value: storage.name }
        { name: 'AzureWebJobsStorage__credential', value: 'managedidentity' }
        { name: 'Bus__Namespace', value: '${bus.name}.servicebus.windows.net' }
        { name: 'APPLICATIONINSIGHTS_CONNECTION_STRING', value: insights.properties.ConnectionString }
        { name: 'WEBSITE_RUN_FROM_PACKAGE', value: '1' }
      ]
    }
  }
}

resource apiBlob 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(inbox.id, apiIdentity.id, roleIds.blobContributor)
  scope: inbox
  properties: {
    principalId: apiIdentity.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roleIds.blobContributor)
  }
}

resource functionStorage 'Microsoft.Authorization/roleAssignments@2022-04-01' = [
  for role in [
    roleIds.blobOwner
    roleIds.queueContributor
    roleIds.accountContributor
  ]: {
    name: guid(storage.id, worker.id, role)
    scope: storage
    properties: {
      principalId: worker.identity.principalId
      principalType: 'ServicePrincipal'
      roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', role)
    }
  }
]

resource apiBus 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(queue.id, apiIdentity.id, roleIds.receiver)
  scope: queue
  properties: {
    principalId: apiIdentity.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roleIds.receiver)
  }
}

resource workerBus 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(queue.id, worker.id, roleIds.sender)
  scope: queue
  properties: {
    principalId: worker.identity.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roleIds.sender)
  }
}

resource apiVault 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(vault.id, apiIdentity.id, roleIds.secretsUser)
  scope: vault
  properties: {
    principalId: apiIdentity.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roleIds.secretsUser)
  }
}

module monitor 'monitor.bicep' = {
  name: 'observability'
  params: {
    location: location
    base: base
    insightsId: insights.id
    workspaceId: workspace.id
    busId: bus.id
    alertEmail: alertEmail
  }
}

output apiName string = api.name
output apiUrl string = 'https://${api.properties.defaultHostName}'
output apiIdentityClientId string = apiIdentity.properties.clientId
output functionName string = worker.name
output sqlName string = sql.name
output sqlFqdn string = sql.properties.fullyQualifiedDomainName
output databaseName string = database.name
output storageName string = storage.name
output busName string = bus.name
output insightsName string = insights.name
