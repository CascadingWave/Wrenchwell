// Azure Front Door (Standard): the public entry. HTTPS only (HTTP redirected), TLS 1.2+, a Front Door managed certificate for your host
// name once its DNS validation record exists (docs/install/azure.md step 6). The only origin is the web app; the web app refuses
// requests that do not carry this profile's id (X-Azure-FDID).
param namePrefix string
param tags object
param profileName string
param webFqdn string
param publicHostname string
@description('Gate 4 (CSE-A-1): the shared key Front Door adds to every request; the web app refuses requests without it.')
@secure()
param edgeKey string

resource profile 'Microsoft.Cdn/profiles@2024-09-01' existing = { name: profileName }

resource endpoint 'Microsoft.Cdn/profiles/afdEndpoints@2024-09-01' = {
  parent: profile
  name: '${namePrefix}-ep'
  location: 'global'
  tags: tags
  properties: { enabledState: 'Enabled' }
}

resource group 'Microsoft.Cdn/profiles/originGroups@2024-09-01' = {
  parent: profile
  name: 'web'
  properties: {
    loadBalancingSettings: { sampleSize: 4, successfulSamplesRequired: 3 }
    healthProbeSettings: { probePath: '/healthz', probeRequestType: 'GET', probeProtocol: 'Https', probeIntervalInSeconds: 60 }
  }
}

resource origin 'Microsoft.Cdn/profiles/originGroups/origins@2024-09-01' = {
  parent: group
  name: 'web'
  properties: {
    hostName: webFqdn
    originHostHeader: webFqdn
    httpsPort: 443
    httpPort: 80
    priority: 1
    weight: 1000
    enforceCertificateNameCheck: true
  }
}

resource domain 'Microsoft.Cdn/profiles/customDomains@2024-09-01' = {
  parent: profile
  name: replace(publicHostname, '.', '-')
  properties: {
    hostName: publicHostname
    tlsSettings: { certificateType: 'ManagedCertificate', minimumTlsVersion: 'TLS12' }
  }
}

resource ruleSet 'Microsoft.Cdn/profiles/ruleSets@2024-09-01' = {
  parent: profile
  name: 'edgekey'
}

resource addKey 'Microsoft.Cdn/profiles/ruleSets/rules@2024-09-01' = {
  parent: ruleSet
  name: 'addEdgeKey'
  properties: {
    order: 1
    conditions: []
    actions: [
      {
        name: 'ModifyRequestHeader'
        parameters: { typeName: 'DeliveryRuleHeaderActionParameters', headerAction: 'Overwrite', headerName: 'X-WW-Edge-Key', value: edgeKey }
      }
    ]
  }
}

resource route 'Microsoft.Cdn/profiles/afdEndpoints/routes@2024-09-01' = {
  parent: endpoint
  name: 'all'
  dependsOn: [ origin, addKey ]
  properties: {
    originGroup: { id: group.id }
    ruleSets: [ { id: ruleSet.id } ]
    customDomains: [ { id: domain.id } ]
    supportedProtocols: [ 'Http', 'Https' ]
    patternsToMatch: [ '/*' ]
    forwardingProtocol: 'HttpsOnly'
    httpsRedirect: 'Enabled'
    linkToDefaultDomain: 'Enabled'
  }
}

output endpointHostName string = endpoint.properties.hostName
@description('Add a TXT record _dnsauth.<your host name> with this value, then a CNAME of your host name to endpointHostName.')
output domainValidationToken string = domain.properties.validationProperties.validationToken
