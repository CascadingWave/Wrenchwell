// Wrenchwell Azure kit (Run 18 R3): one virtual network. The Container Apps environment and the database live on private
// subnets; only Azure Front Door reaches the web app from the internet.
param namePrefix string
param location string
param tags object
@description('Address space of the virtual network (adjust if it overlaps your other networks).')
param addressPrefix string = '10.20.0.0/16'
param acaSubnetPrefix string = '10.20.0.0/23'
param postgresSubnetPrefix string = '10.20.4.0/24'
param dbVmSubnetPrefix string = '10.20.5.0/24'

resource vnet 'Microsoft.Network/virtualNetworks@2024-05-01' = {
  name: '${namePrefix}-vnet'
  location: location
  tags: tags
  properties: {
    addressSpace: { addressPrefixes: [ addressPrefix ] }
    subnets: [
      {
        name: 'aca'
        properties: {
          addressPrefix: acaSubnetPrefix
          delegations: [ { name: 'aca', properties: { serviceName: 'Microsoft.App/environments' } } ]
        }
      }
      {
        name: 'postgres'
        properties: {
          addressPrefix: postgresSubnetPrefix
          delegations: [ { name: 'pg', properties: { serviceName: 'Microsoft.DBforPostgreSQL/flexibleServers' } } ]
        }
      }
      {
        name: 'dbvm'
        properties: { addressPrefix: dbVmSubnetPrefix }
      }
    ]
  }
}

output vnetId string = vnet.id
output acaSubnetId string = vnet.properties.subnets[0].id
output postgresSubnetId string = vnet.properties.subnets[1].id
output dbVmSubnetId string = vnet.properties.subnets[2].id
output acaSubnetPrefix string = acaSubnetPrefix
