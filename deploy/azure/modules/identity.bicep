// Two user-assigned managed identities (Gate 4, CSE-D-1). The app identity (API, Worker, web) reads only the app and operator
// passwords and the edge key, pulls the images and reads and writes the blob containers. The tools identity (the tools job only) also
// reads the owner and administrator passwords. No password or key is used for any of those (F1963, RS-7).
param namePrefix string
param location string
param tags object

resource app 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: '${namePrefix}-id'
  location: location
  tags: tags
}

resource tools 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: '${namePrefix}-tools-id'
  location: location
  tags: tags
}

output id string = app.id
output principalId string = app.properties.principalId
output clientId string = app.properties.clientId
output toolsId string = tools.id
output toolsPrincipalId string = tools.properties.principalId
output toolsClientId string = tools.properties.clientId
