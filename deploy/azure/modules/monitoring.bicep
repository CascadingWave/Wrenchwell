// Log Analytics workspace for the Container Apps logs (stdout JSON; the product never logs secrets).
param namePrefix string
param location string
param tags object
@minValue(30)
param retentionDays int = 30

resource law 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: '${namePrefix}-logs'
  location: location
  tags: tags
  properties: {
    sku: { name: 'PerGB2018' }
    retentionInDays: retentionDays
  }
}

output workspaceId string = law.id
output name string = law.name
output customerId string = law.properties.customerId
