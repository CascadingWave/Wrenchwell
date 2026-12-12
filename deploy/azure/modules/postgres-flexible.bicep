// Azure Database for PostgreSQL flexible server, version 18 (current minor 18.6 per the supported-versions page, documentation read on
// 2026-12-08, not verified by deployment). Private access only (delegated subnet + private DNS zone); TLS required. The product needs no
// extension (azure.extensions stays empty). The administrator is not a superuser: the tools job runs bootstrap-managed (F1958).
param namePrefix string
param location string
param tags object
param subnetId string
param vnetId string
@allowed([ '18' ])
param version string = '18'
param skuName string = 'Standard_D2ds_v5'
@allowed([ 'Burstable', 'GeneralPurpose', 'MemoryOptimized' ])
param skuTier string = 'GeneralPurpose'
@minValue(32)
param storageGb int = 64
@minValue(7)
@maxValue(35)
param backupRetentionDays int = 14
@allowed([ 'Disabled', 'ZoneRedundant', 'SameZone' ])
param highAvailability string = 'Disabled'
param adminLogin string
@secure()
param adminPassword string

var serverName = '${namePrefix}-pg-${take(uniqueString(resourceGroup().id), 6)}'

resource dns 'Microsoft.Network/privateDnsZones@2024-06-01' = {
  name: '${serverName}.private.postgres.database.azure.com'
  location: 'global'
  tags: tags
}

resource link 'Microsoft.Network/privateDnsZones/virtualNetworkLinks@2024-06-01' = {
  parent: dns
  name: 'vnet'
  location: 'global'
  properties: { registrationEnabled: false, virtualNetwork: { id: vnetId } }
}

resource pg 'Microsoft.DBforPostgreSQL/flexibleServers@2024-08-01' = {
  name: serverName
  location: location
  tags: tags
  sku: { name: skuName, tier: skuTier }
  properties: {
    version: version
    administratorLogin: adminLogin
    administratorLoginPassword: adminPassword
    authConfig: { passwordAuth: 'Enabled', activeDirectoryAuth: 'Disabled' }
    storage: { storageSizeGB: storageGb, autoGrow: 'Enabled' }
    backup: { backupRetentionDays: backupRetentionDays, geoRedundantBackup: 'Disabled' }
    highAvailability: { mode: highAvailability }
    network: { delegatedSubnetResourceId: subnetId, privateDnsZoneArmResourceId: dns.id, publicNetworkAccess: 'Disabled' }
  }
  dependsOn: [ link ]
}

resource tls 'Microsoft.DBforPostgreSQL/flexibleServers/configurations@2024-08-01' = {
  parent: pg
  name: 'require_secure_transport'
  properties: { value: 'on', source: 'user-override' }
}

// Gate 4 (CSE-D-8): the database server cannot be deleted by mistake
resource pgLock 'Microsoft.Authorization/locks@2020-05-01' = {
  name: '${pg.name}-cannot-delete'
  scope: pg
  properties: { level: 'CanNotDelete', notes: 'Wrenchwell database. Remove the lock deliberately first.' }
}

output host string = pg.properties.fullyQualifiedDomainName
output name string = pg.name
