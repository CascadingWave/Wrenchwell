// Private container registry for the Wrenchwell images (loaded from the release tarball and pushed by install.ps1/.sh).
// Admin user off; the apps pull with the managed identity (AcrPull).
param namePrefix string
param location string
param tags object
param principalId string
param toolsPrincipalId string

// built-in role definition id: AcrPull (a public constant)
var acrPullRoleId = '7f951dda-4ed3-4680-a7ca-43fe172d538d'
var acrPull = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', acrPullRoleId)

resource acr 'Microsoft.ContainerRegistry/registries@2023-07-01' = {
  name: '${namePrefix}acr${uniqueString(resourceGroup().id)}'
  location: location
  tags: tags
  sku: { name: 'Standard' }
  properties: { adminUserEnabled: false }
}

resource pull 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(acr.id, principalId, acrPull)
  scope: acr
  properties: { roleDefinitionId: acrPull, principalId: principalId, principalType: 'ServicePrincipal' }
}

resource pullTools 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(acr.id, toolsPrincipalId, acrPull)
  scope: acr
  properties: { roleDefinitionId: acrPull, principalId: toolsPrincipalId, principalType: 'ServicePrincipal' }
}

output name string = acr.name
output loginServer string = acr.properties.loginServer
