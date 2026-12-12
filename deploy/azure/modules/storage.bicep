// Storage account: blob containers for stored files and backups (Storage:Provider AzureBlob, F1963) with versioning and soft delete,
// and an Azure Files share for the Data Protection key ring shared by every API copy, the Worker and the tools job (F1953).
param namePrefix string
param location string
param tags object
param principalId string
param toolsPrincipalId string
@allowed([ 'Standard_LRS', 'Standard_ZRS', 'Standard_GRS', 'Standard_GZRS' ])
param skuName string = 'Standard_ZRS'
@minValue(7)
param softDeleteDays int = 30

// built-in role definition id: Storage Blob Data Contributor (a public constant)
var blobContributorRoleId = 'ba92f5b4-2d11-453d-a403-e96b0029c9fe'
var blobContributor = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', blobContributorRoleId)

resource sa 'Microsoft.Storage/storageAccounts@2023-05-01' = {
  name: take('${namePrefix}st${uniqueString(resourceGroup().id)}', 24)
  location: location
  tags: tags
  sku: { name: skuName }
  kind: 'StorageV2'
  properties: {
    minimumTlsVersion: 'TLS1_2'
    allowBlobPublicAccess: false
    supportsHttpsTrafficOnly: true
    // the Azure Files mount of Container Apps authenticates with the account key; blobs are reached with the managed identity
    allowSharedKeyAccess: true
  }
}

resource blob 'Microsoft.Storage/storageAccounts/blobServices@2023-05-01' = {
  parent: sa
  name: 'default'
  properties: {
    isVersioningEnabled: true
    deleteRetentionPolicy: { enabled: true, days: softDeleteDays }
    containerDeleteRetentionPolicy: { enabled: true, days: softDeleteDays }
  }
}

resource files 'Microsoft.Storage/storageAccounts/blobServices/containers@2023-05-01' = { parent: blob, name: 'wrenchwell-files', properties: { publicAccess: 'None' } }
resource backups 'Microsoft.Storage/storageAccounts/blobServices/containers@2023-05-01' = { parent: blob, name: 'wrenchwell-backups', properties: { publicAccess: 'None' } }

resource fileSvc 'Microsoft.Storage/storageAccounts/fileServices@2023-05-01' = {
  parent: sa
  name: 'default'
  properties: { shareDeleteRetentionPolicy: { enabled: true, days: softDeleteDays } }
}

resource keys 'Microsoft.Storage/storageAccounts/fileServices/shares@2023-05-01' = { parent: fileSvc, name: 'wrenchwell-keys', properties: { shareQuota: 1 } }

// Gate 4 (CSE-D-6): blob data access is scoped to the two containers, for the app identity and the tools identity
resource contribFilesApp 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(files.id, principalId, blobContributor)
  scope: files
  properties: { roleDefinitionId: blobContributor, principalId: principalId, principalType: 'ServicePrincipal' }
}
resource contribBackupsApp 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(backups.id, principalId, blobContributor)
  scope: backups
  properties: { roleDefinitionId: blobContributor, principalId: principalId, principalType: 'ServicePrincipal' }
}
resource contribFilesTools 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(files.id, toolsPrincipalId, blobContributor)
  scope: files
  properties: { roleDefinitionId: blobContributor, principalId: toolsPrincipalId, principalType: 'ServicePrincipal' }
}
resource contribBackupsTools 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(backups.id, toolsPrincipalId, blobContributor)
  scope: backups
  properties: { roleDefinitionId: blobContributor, principalId: toolsPrincipalId, principalType: 'ServicePrincipal' }
}

// Gate 4 (CSE-C-3, retention): bytes the product removed do not live on as old versions: previous versions in the files container are
// deleted once they are more than 30 days past their creation (code review CR2-8: Azure counts a version's age from when it was
// created, so an old version may go at the next daily run; the S3 kit counts 30 days differently); the backups container keeps its versions
resource lifecycle 'Microsoft.Storage/storageAccounts/managementPolicies@2023-05-01' = {
  parent: sa
  name: 'default'
  properties: {
    policy: {
      rules: [
        {
          name: 'files-expire-old-versions'
          enabled: true
          type: 'Lifecycle'
          definition: {
            filters: { blobTypes: [ 'blockBlob' ], prefixMatch: [ 'wrenchwell-files/' ] }
            actions: { version: { delete: { daysAfterCreationGreaterThan: 30 } } }
          }
        }
      ]
    }
  }
}

// Gate 4 (CSE-D-8): the account holding every stored file, backup and the key ring cannot be deleted by mistake
resource saLock 'Microsoft.Authorization/locks@2020-05-01' = {
  name: '${sa.name}-cannot-delete'
  scope: sa
  properties: { level: 'CanNotDelete', notes: 'Wrenchwell stored files, backups and the key ring. Remove the lock deliberately first.' }
}

output name string = sa.name
output blobEndpoint string = sa.properties.primaryEndpoints.blob
output filesContainer string = files.name
output backupsContainer string = backups.name
output keysShare string = keys.name
