// Key Vault (RBAC, soft delete, purge protection) holding the four database passwords and the Front Door edge key the install script
// generated. Container Apps mounts the passwords as FILES (the product reads passwords only from files, D35). Gate 4 (CSE-D-1): each
// identity may read only the secrets it uses: role assignments are scoped to the single secrets, not to the vault.
param namePrefix string
param location string
param tags object
param principalId string
param toolsPrincipalId string
@secure()
param pgAdminPassword string
@secure()
param ownerPassword string
@secure()
param appPassword string
@secure()
param operatorPassword string
@secure()
param edgeKey string

// built-in role definition id: Key Vault Secrets User (a public constant)
var secretsUserRoleId = '4633458b-17de-408a-b874-0445c86b69e6'
var secretsUser = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', secretsUserRoleId)

resource kv 'Microsoft.KeyVault/vaults@2023-07-01' = {
  name: '${namePrefix}-kv-${take(uniqueString(resourceGroup().id), 6)}'
  location: location
  tags: tags
  properties: {
    tenantId: subscription().tenantId
    sku: { family: 'A', name: 'standard' }
    enableRbacAuthorization: true
    enableSoftDelete: true
    softDeleteRetentionInDays: 90
    enablePurgeProtection: true
    publicNetworkAccess: 'Enabled'
    networkAcls: { bypass: 'AzureServices', defaultAction: 'Allow' }
  }
}

resource sPg 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = { parent: kv, name: 'pg-admin-password', properties: { value: pgAdminPassword } }
resource sOwner 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = { parent: kv, name: 'ww-owner-password', properties: { value: ownerPassword } }
resource sApp 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = { parent: kv, name: 'ww-app-password', properties: { value: appPassword } }
resource sOp 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = { parent: kv, name: 'ww-operator-password', properties: { value: operatorPassword } }
resource sEdge 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = { parent: kv, name: 'edge-key', properties: { value: edgeKey } }

// the app identity: the app and operator passwords and the edge key
resource appReadApp 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(sApp.id, principalId, secretsUser)
  scope: sApp
  properties: { roleDefinitionId: secretsUser, principalId: principalId, principalType: 'ServicePrincipal' }
}
resource appReadOp 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(sOp.id, principalId, secretsUser)
  scope: sOp
  properties: { roleDefinitionId: secretsUser, principalId: principalId, principalType: 'ServicePrincipal' }
}
resource appReadEdge 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(sEdge.id, principalId, secretsUser)
  scope: sEdge
  properties: { roleDefinitionId: secretsUser, principalId: principalId, principalType: 'ServicePrincipal' }
}
// the tools identity: the owner and administrator passwords (bootstrap-managed, migrate) and the app and operator passwords
resource toolsReadOwner 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(sOwner.id, toolsPrincipalId, secretsUser)
  scope: sOwner
  properties: { roleDefinitionId: secretsUser, principalId: toolsPrincipalId, principalType: 'ServicePrincipal' }
}
resource toolsReadPg 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(sPg.id, toolsPrincipalId, secretsUser)
  scope: sPg
  properties: { roleDefinitionId: secretsUser, principalId: toolsPrincipalId, principalType: 'ServicePrincipal' }
}
resource toolsReadApp 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(sApp.id, toolsPrincipalId, secretsUser)
  scope: sApp
  properties: { roleDefinitionId: secretsUser, principalId: toolsPrincipalId, principalType: 'ServicePrincipal' }
}
resource toolsReadOp 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(sOp.id, toolsPrincipalId, secretsUser)
  scope: sOp
  properties: { roleDefinitionId: secretsUser, principalId: toolsPrincipalId, principalType: 'ServicePrincipal' }
}

output name string = kv.name
output uri string = kv.properties.vaultUri
