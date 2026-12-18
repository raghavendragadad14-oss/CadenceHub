// CadenceHub on Azure Container Apps.
//
// Creates: Log Analytics, a container registry, a managed identity that pulls images,
// Azure SQL (serverless), a storage account with a file share for imports,
// a Container Apps environment and the CadenceHub container app.
//
// Two passes (see README-azure.md):
//   1. Deploy with image = '' to create everything except the app.
//   2. Build the image into the registry, then deploy again with image = '<registry>/cadencehub:<tag>'.

targetScope = 'resourceGroup'

@description('Short name used in resource names, e.g. "cadencehub". Lower case letters and numbers.')
@minLength(3)
@maxLength(12)
param appName string = 'cadencehub'

param location string = resourceGroup().location

@description('Full image name in the registry, e.g. cadencehubacr.azurecr.io/cadencehub:1.0.0. Leave empty on the first pass.')
param image string = ''

@description('SQL administrator login.')
param sqlAdminLogin string = 'cadencehubadmin'

@secure()
@description('SQL administrator password (at least 12 characters, with upper, lower, digit and symbol).')
param sqlAdminPassword string

@description('Email of the first CadenceHub admin, created on first start.')
param adminEmail string

@secure()
@description('Temporary password for the first admin. They must change it at first sign-in.')
param adminPassword string

@description('Outlook: Entra app registration (client) ID. Leave empty to set up Outlook later.')
param microsoftClientId string = ''

@secure()
param microsoftClientSecret string = ''

@description('"common" for work and personal Microsoft accounts, "organizations" for work accounts only, or one tenant ID.')
param microsoftTenantId string = 'common'

@description('Calling: "Twilio", "Test" (simulated, for demos) or "" for off.')
param telephonyProvider string = ''

param twilioAccountSid string = ''

@secure()
param twilioAuthToken string = ''

param twilioFromNumber string = ''

@description('Minimum running copies. Keep at least 1: background jobs (imports, wait steps, email sync) run inside the app.')
@minValue(1)
param minReplicas int = 1

@maxValue(10)
param maxReplicas int = 3

var suffix = uniqueString(resourceGroup().id)
var acrName = take('${appName}acr${suffix}', 50)
var sqlServerName = '${appName}-sql-${suffix}'
var storageName = take('${appName}st${suffix}', 24)
var shareName = 'cadencehub-data'

resource logs 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: '${appName}-logs'
  location: location
  properties: {
    sku: { name: 'PerGB2018' }
    retentionInDays: 30
  }
}

resource acr 'Microsoft.ContainerRegistry/registries@2023-07-01' = {
  name: acrName
  location: location
  sku: { name: 'Basic' }
  properties: { adminUserEnabled: false }
}

resource identity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: '${appName}-identity'
  location: location
}

// AcrPull, so the app pulls images with its identity instead of a registry password.
resource acrPull 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(acr.id, identity.id, 'acrpull')
  scope: acr
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '7f951dda-4ed3-4680-a7ca-43fe172d538d')
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

resource sql 'Microsoft.Sql/servers@2023-08-01-preview' = {
  name: sqlServerName
  location: location
  properties: {
    administratorLogin: sqlAdminLogin
    administratorLoginPassword: sqlAdminPassword
    minimalTlsVersion: '1.2'
    publicNetworkAccess: 'Enabled'
  }
}

// Lets Azure services (including Container Apps) reach the server. Tighten with a private network later if needed.
resource sqlAllowAzure 'Microsoft.Sql/servers/firewallRules@2023-08-01-preview' = {
  parent: sql
  name: 'AllowAzureServices'
  properties: {
    startIpAddress: '0.0.0.0'
    endIpAddress: '0.0.0.0'
  }
}

resource db 'Microsoft.Sql/servers/databases@2023-08-01-preview' = {
  parent: sql
  name: 'CadenceHub'
  location: location
  sku: {
    name: 'GP_S_Gen5'
    tier: 'GeneralPurpose'
    family: 'Gen5'
    capacity: 2
  }
  properties: {
    minCapacity: json('0.5')
    autoPauseDelay: 60
    requestedBackupStorageRedundancy: 'Local'
  }
}

resource storage 'Microsoft.Storage/storageAccounts@2023-05-01' = {
  name: storageName
  location: location
  kind: 'StorageV2'
  sku: { name: 'Standard_LRS' }
  properties: {
    minimumTlsVersion: 'TLS1_2'
    allowBlobPublicAccess: false
    supportsHttpsTrafficOnly: true
  }
}

resource files 'Microsoft.Storage/storageAccounts/fileServices@2023-05-01' = {
  parent: storage
  name: 'default'
}

resource share 'Microsoft.Storage/storageAccounts/fileServices/shares@2023-05-01' = {
  parent: files
  name: shareName
  properties: { shareQuota: 10 }
}

resource env 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: '${appName}-env'
  location: location
  properties: {
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: logs.properties.customerId
        sharedKey: logs.listKeys().primarySharedKey
      }
    }
  }
}

resource envStorage 'Microsoft.App/managedEnvironments/storages@2024-03-01' = {
  parent: env
  name: 'cadencehub-data'
  properties: {
    azureFile: {
      accountName: storage.name
      accountKey: storage.listKeys().keys[0].value
      shareName: shareName
      accessMode: 'ReadWrite'
    }
  }
}

var sqlConnection = 'Server=tcp:${sql.properties.fullyQualifiedDomainName},1433;Database=${db.name};User ID=${sqlAdminLogin};Password=${sqlAdminPassword};Encrypt=True;TrustServerCertificate=False;Connection Timeout=30;MultipleActiveResultSets=True'

// Secrets are only added when they have a value.
var secrets = concat(
  [
    { name: 'sql-connection', value: sqlConnection }
    { name: 'admin-password', value: adminPassword }
  ],
  empty(microsoftClientSecret) ? [] : [ { name: 'microsoft-client-secret', value: microsoftClientSecret } ],
  empty(twilioAuthToken) ? [] : [ { name: 'twilio-auth-token', value: twilioAuthToken } ]
)

var envVars = concat(
  [
    { name: 'ASPNETCORE_ENVIRONMENT', value: 'Production' }
    { name: 'ConnectionStrings__DefaultConnection', secretRef: 'sql-connection' }
    { name: 'Seed__Admin__Email', value: adminEmail }
    { name: 'Seed__Admin__Password', secretRef: 'admin-password' }
    { name: 'Seed__Admin__MustChangePassword', value: 'true' }
    { name: 'Imports__Folder', value: '/mnt/data/imports' }
    { name: 'App__PublicUrl', value: 'https://${appName}.${env.properties.defaultDomain}' }
    { name: 'Microsoft__TenantId', value: microsoftTenantId }
    { name: 'Microsoft__ClientId', value: microsoftClientId }
    { name: 'Telephony__Provider', value: telephonyProvider }
    { name: 'Twilio__AccountSid', value: twilioAccountSid }
    { name: 'Twilio__FromNumber', value: twilioFromNumber }
  ],
  empty(microsoftClientSecret) ? [] : [ { name: 'Microsoft__ClientSecret', secretRef: 'microsoft-client-secret' } ],
  empty(twilioAuthToken) ? [] : [ { name: 'Twilio__AuthToken', secretRef: 'twilio-auth-token' } ]
)

resource app 'Microsoft.App/containerApps@2024-03-01' = if (!empty(image)) {
  name: appName
  location: location
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${identity.id}': {} }
  }
  dependsOn: [ acrPull, envStorage, sqlAllowAzure ]
  properties: {
    managedEnvironmentId: env.id
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: {
        external: true
        targetPort: 8080
        transport: 'auto'
        allowInsecure: false
      }
      registries: [
        { server: acr.properties.loginServer, identity: identity.id }
      ]
      secrets: secrets
    }
    template: {
      containers: [
        {
          name: 'web'
          image: image
          resources: { cpu: json('0.5'), memory: '1Gi' }
          env: envVars
          volumeMounts: [ { volumeName: 'data', mountPath: '/mnt/data' } ]
          probes: [
            {
              type: 'Startup'
              httpGet: { path: '/health/live', port: 8080 }
              initialDelaySeconds: 5
              periodSeconds: 5
              failureThreshold: 36 // first start runs database migrations
            }
            {
              type: 'Liveness'
              httpGet: { path: '/health/live', port: 8080 }
              periodSeconds: 30
            }
            {
              type: 'Readiness'
              httpGet: { path: '/health/ready', port: 8080 }
              periodSeconds: 15
              failureThreshold: 4 // serverless SQL can take a while to wake up
            }
          ]
        }
      ]
      volumes: [ { name: 'data', storageType: 'AzureFile', storageName: envStorage.name } ]
      scale: {
        minReplicas: minReplicas
        maxReplicas: maxReplicas
        rules: [ { name: 'http', http: { metadata: { concurrentRequests: '50' } } } ]
      }
    }
  }
}

output registryName string = acr.name
output registryServer string = acr.properties.loginServer
output appUrl string = empty(image) ? '' : 'https://${app.properties.configuration.ingress.fqdn}'
output sqlServer string = sql.properties.fullyQualifiedDomainName
