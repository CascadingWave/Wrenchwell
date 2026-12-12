// Container Apps: one environment on the private 'aca' subnet; the API (internal ingress, scales out), the Worker (exactly one copy),
// the web proxy (Caddy in edge mode behind Azure Front Door; external ingress that refuses requests without this Front Door's id) and a
// manual job for the tools commands (bootstrap-managed, migrate, bootstrap-admin, files-archive, backup-put ...).
// Every password is a Key Vault secret mounted as a FILE under /run/secrets (D35); no password is an environment value. The Data
// Protection key ring is the shared Azure Files share mounted at /data/keys by every app and the job (F1953). Stored files and backups
// are blob containers reached with the managed identity (Storage:Provider AzureBlob, F1963).
param namePrefix string
param location string
param tags object
param subnetId string
@description('Address range of the aca subnet: the API trusts X-Forwarded-For only from it (Web:TrustedProxies, F1997).')
param acaSubnetPrefix string
param logAnalyticsName string
param identityId string
param identityClientId string
@description('The tools identity (Gate 4, CSE-D-1): only the tools job uses it; it alone reads the owner and administrator passwords.')
param toolsIdentityId string
param toolsIdentityClientId string
param registryServer string
param imageTag string
param keyVaultUri string
param storageAccountName string
param blobEndpoint string
param filesContainer string
param backupsContainer string
param keysShare string
param dbHost string
param dbName string
@allowed([ 'flexible', 'vm' ])
param postgresMode string
param dbAdminLogin string
param publicHostname string
param frontDoorId string
param defaultOrganization string
@minValue(1)
param apiMinReplicas int
@minValue(1)
@maxValue(10)
param apiMaxReplicas int
@description('Intended total per-address limit on the credential routes; each API copy gets total / apiMaxReplicas, rounded up (F1954).')
param authRequestsTotal int
@description('Intended total per-address limit for callers without a session; divided the same way.')
param anonymousRequestsTotal int

resource law 'Microsoft.OperationalInsights/workspaces@2023-09-01' existing = { name: logAnalyticsName }
resource sa 'Microsoft.Storage/storageAccounts@2023-05-01' existing = { name: storageAccountName }

var authPerCopy = (authRequestsTotal + apiMaxReplicas - 1) / apiMaxReplicas
var anonymousPerCopy = (anonymousRequestsTotal + apiMaxReplicas - 1) / apiMaxReplicas
var image = '${registryServer}/wrenchwell'
var publicUrl = 'https://${publicHostname}'
var registries = [ { server: registryServer, identity: identityId } ]
var identity = { type: 'UserAssigned', userAssignedIdentities: { '${identityId}': {} } }
var toolsRegistries = [ { server: registryServer, identity: toolsIdentityId } ]
var toolsIdentity = { type: 'UserAssigned', userAssignedIdentities: { '${toolsIdentityId}': {} } }
var appSecrets = [
  { name: 'ww-app-password', keyVaultUrl: '${keyVaultUri}secrets/ww-app-password', identity: identityId }
  { name: 'ww-operator-password', keyVaultUrl: '${keyVaultUri}secrets/ww-operator-password', identity: identityId }
]
var toolSecrets = [
  { name: 'ww-app-password', keyVaultUrl: '${keyVaultUri}secrets/ww-app-password', identity: toolsIdentityId }
  { name: 'ww-operator-password', keyVaultUrl: '${keyVaultUri}secrets/ww-operator-password', identity: toolsIdentityId }
  { name: 'ww-owner-password', keyVaultUrl: '${keyVaultUri}secrets/ww-owner-password', identity: toolsIdentityId }
  { name: 'pg-admin-password', keyVaultUrl: '${keyVaultUri}secrets/pg-admin-password', identity: toolsIdentityId }
]
var volumes = [
  { name: 'secrets', storageType: 'Secret' }
  { name: 'keys', storageType: 'AzureFile', storageName: 'keys' }
]
var mounts = [
  { volumeName: 'secrets', mountPath: '/run/secrets' }
  { volumeName: 'keys', mountPath: '/data/keys' }
]
// the settings the API, Worker and tools share (deploy/compose.yaml x-app-env, cloud form)
var appEnv = [
  { name: 'WW_Db__Host', value: dbHost }
  { name: 'WW_Db__Port', value: '5432' }
  { name: 'WW_Db__Name', value: dbName }
  { name: 'WW_Db__AppPasswordFile', value: '/run/secrets/ww-app-password' }
  { name: 'WW_Db__OperatorPasswordFile', value: '/run/secrets/ww-operator-password' }
  // flexible server: TLS verified against the platform trust store (F1961); the VM fallback stays inside the virtual network
  { name: 'WW_Db__SslMode', value: postgresMode == 'flexible' ? 'VerifyFull' : 'Prefer' }
  { name: 'WW_DataProtection__KeyPath', value: '/data/keys' }
  { name: 'WW_Storage__Provider', value: 'AzureBlob' }
  { name: 'WW_Storage__AzureBlob__ServiceUri', value: blobEndpoint }
  { name: 'WW_Storage__AzureBlob__Container', value: filesContainer }
  { name: 'WW_Storage__AzureBlob__BackupContainer', value: backupsContainer }
  { name: 'WW_Identity__DefaultOrganization', value: defaultOrganization }
  { name: 'WW_Notifications__PublicBaseUrl', value: publicUrl }
  { name: 'Logging__Console__FormatterName', value: 'json' }
]

resource env 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: '${namePrefix}-env'
  location: location
  tags: tags
  properties: {
    vnetConfiguration: { infrastructureSubnetId: subnetId, internal: false }
    workloadProfiles: [ { name: 'Consumption', workloadProfileType: 'Consumption' } ]
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: { customerId: law.properties.customerId, sharedKey: law.listKeys().primarySharedKey }
    }
  }
}

resource keysStorage 'Microsoft.App/managedEnvironments/storages@2024-03-01' = {
  parent: env
  name: 'keys'
  properties: {
    azureFile: { accountName: sa.name, accountKey: sa.listKeys().keys[0].value, shareName: keysShare, accessMode: 'ReadWrite' }
  }
}

resource api 'Microsoft.App/containerApps@2024-03-01' = {
  name: '${namePrefix}-api'
  location: location
  tags: tags
  identity: identity
  dependsOn: [ keysStorage ]
  properties: {
    environmentId: env.id
    workloadProfileName: 'Consumption'
    configuration: {
      ingress: { external: false, targetPort: 5400, transport: 'http', allowInsecure: true }
      registries: registries
      secrets: appSecrets
    }
    template: {
      containers: [ {
        name: 'api'
        image: '${image}/api:${imageTag}'
        resources: { cpu: json('1.0'), memory: '2Gi' }
        env: concat(appEnv, [
          // each container names its own identity (code review CR1-4: the tools job uses the tools identity, so it is not in appEnv)
          { name: 'WW_Storage__AzureBlob__ManagedIdentityClientId', value: identityClientId }
          { name: 'WW_Web__SecureCookies', value: 'true' }
          // the client address: X-Forwarded-For trusted only from the aca subnet, two hops (Container Apps ingress, then the web proxy)
          { name: 'WW_Web__TrustedProxies', value: acaSubnetPrefix }
          { name: 'WW_Web__ForwardLimit', value: '2' }
          // request limits are per API copy (docs/install/scaling.md 3.3): the intended totals divided by the maximum copies
          { name: 'WW_Web__AuthRequestsPerWindow', value: string(authPerCopy) }
          { name: 'WW_Web__AnonymousRequestsPerWindow', value: string(anonymousPerCopy) }
          { name: 'WW_Operator__Enabled', value: 'false' }
        ])
        volumeMounts: mounts
        probes: [
          { type: 'Liveness', httpGet: { path: '/healthz', port: 5400 }, periodSeconds: 15 }
          { type: 'Readiness', httpGet: { path: '/healthz', port: 5400 }, periodSeconds: 10 }
        ]
      } ]
      scale: { minReplicas: apiMinReplicas, maxReplicas: apiMaxReplicas, rules: [ { name: 'http', http: { metadata: { concurrentRequests: '50' } } } ] }
      volumes: volumes
    }
  }
}

resource worker 'Microsoft.App/containerApps@2024-03-01' = {
  name: '${namePrefix}-worker'
  location: location
  tags: tags
  identity: identity
  dependsOn: [ keysStorage ]
  properties: {
    environmentId: env.id
    workloadProfileName: 'Consumption'
    configuration: { registries: registries, secrets: appSecrets }
    template: {
      containers: [ {
        name: 'worker'
        image: '${image}/worker:${imageTag}'
        resources: { cpu: json('0.5'), memory: '1Gi' }
        env: concat(appEnv, [
          { name: 'WW_Storage__AzureBlob__ManagedIdentityClientId', value: identityClientId }
          { name: 'WW_Jobs__IntervalSeconds', value: '30' }
        ])
        volumeMounts: mounts
        probes: [ { type: 'Liveness', httpGet: { path: '/healthz', port: 5401 }, periodSeconds: 15 } ]
      } ]
      // exactly one Worker (docs/install/scaling.md 1)
      scale: { minReplicas: 1, maxReplicas: 1 }
      volumes: volumes
    }
  }
}

resource web 'Microsoft.App/containerApps@2024-03-01' = {
  name: '${namePrefix}-web'
  location: location
  tags: tags
  identity: identity
  properties: {
    environmentId: env.id
    workloadProfileName: 'Consumption'
    configuration: {
      ingress: { external: true, targetPort: 8080, transport: 'http', allowInsecure: false }
      registries: registries
      // Gate 4 (CSE-A-1): the shared key Front Door adds to every request (X-WW-Edge-Key); a request straight to this app lacks it
      secrets: [ { name: 'edge-key', keyVaultUrl: '${keyVaultUri}secrets/edge-key', identity: identityId } ]
    }
    template: {
      containers: [ {
        name: 'web'
        image: '${image}/web:${imageTag}'
        resources: { cpu: json('0.5'), memory: '1Gi' }
        env: [
          { name: 'WW_TLS_MODE', value: 'edge' }
          { name: 'WW_PUBLIC_HOSTNAME', value: publicHostname }
          { name: 'WW_PUBLIC_URL', value: publicUrl }
          // only requests that came through this Front Door profile are served (header X-Azure-FDID)
          { name: 'WW_EDGE_FDID', value: frontDoorId }
          { name: 'WW_EDGE_KEY', secretRef: 'edge-key' }
          { name: 'WW_EDGE_CLIENT_IP_HEADER', value: 'X-Azure-ClientIP' }
          { name: 'WW_API_UPSTREAM', value: '${namePrefix}-api:80' }
        ]
        probes: [ { type: 'Liveness', httpGet: { path: '/healthz', port: 8080 }, periodSeconds: 15 } ]
      } ]
      scale: { minReplicas: 1, maxReplicas: 3 }
    }
  }
}

resource tools 'Microsoft.App/jobs@2024-03-01' = {
  name: '${namePrefix}-tools'
  location: location
  tags: tags
  identity: toolsIdentity
  dependsOn: [ keysStorage ]
  properties: {
    environmentId: env.id
    workloadProfileName: 'Consumption'
    configuration: {
      triggerType: 'Manual'
      replicaTimeout: 3600
      replicaRetryLimit: 0
      manualTriggerConfig: { parallelism: 1, replicaCompletionCount: 1 }
      registries: toolsRegistries
      secrets: toolSecrets
    }
    template: {
      containers: [ {
        name: 'tools'
        image: '${image}/api:${imageTag}'
        // code review (CR1-3): the whole tools command line is ONE argument ($1), split by the shell, so the install scripts set it with
        // az containerapp job update --args '<verb> --flag ...' (az would take a separate --flag value as its own option)
        command: [ 'sh', '-c', 'set -f; eval "exec dotnet /app/tools/Wrenchwell.Tools.dll $1"', 'tools' ]
        args: [ 'bootstrap-verify' ]
        resources: { cpu: json('1.0'), memory: '2Gi' }
        env: concat(appEnv, [
          { name: 'WW_Storage__AzureBlob__ManagedIdentityClientId', value: toolsIdentityClientId }
          { name: 'WW_Db__OwnerPasswordFile', value: '/run/secrets/ww-owner-password' }
          // the managed administrator for bootstrap-managed (CREATEROLE, CREATEDB; not a superuser, F1958)
          { name: 'WW_Db__AdminUser', value: dbAdminLogin }
          { name: 'WW_Db__AdminPasswordFile', value: '/run/secrets/pg-admin-password' }
        ])
        volumeMounts: mounts
      } ]
      volumes: volumes
    }
  }
}

output webFqdn string = web.properties.configuration.ingress.fqdn
output apiName string = api.name
output toolsJobName string = tools.name
output environmentName string = env.name
