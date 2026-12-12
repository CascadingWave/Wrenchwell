// FALLBACK (postgresMode = 'vm'): PostgreSQL 18.6 in a container on a private Linux VM, for a region or subscription where the
// managed flexible server does not offer PostgreSQL 18.6 or later (E1d). No public IP; reachable only from the virtual network. The VM
// reads the PostgreSQL password from Key Vault with its own managed identity at first boot (the password is never in the VM's custom
// data). You run the operating system, its patches and the PostgreSQL backups (docs/install/azure.md "PostgreSQL on a VM").
param namePrefix string
param location string
param tags object
param subnetId string
param keyVaultName string
param vmSize string = 'Standard_D2s_v5'
@minValue(32)
param dataDiskGb int = 64
param adminUsername string = 'wwops'
@description('SSH public key of the operator (public key only; FAKE in the example file).')
param sshPublicKey string
@description('PostgreSQL image, pinned (never latest).')
param postgresImage string = 'docker.io/library/postgres:18.6'

var kvDns = environment().suffixes.keyvaultDns
// built-in role definition id: Key Vault Secrets User (a public constant)
var secretsUserRoleId = '4633458b-17de-408a-b874-0445c86b69e6'
var secretsUser = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', secretsUserRoleId)
var cloudInit = '''
#cloud-config
package_update: true
packages: [ docker.io, jq, curl ]
write_files:
  - path: /usr/local/sbin/ww-pg-start
    permissions: '0700'
    content: |
      #!/bin/sh
      set -eu
      DEV=/dev/disk/azure/scsi1/lun0
      if ! blkid "$DEV" >/dev/null 2>&1; then mkfs.ext4 -L wwpg "$DEV"; fi
      mkdir -p /var/lib/wwpg && mount -L wwpg /var/lib/wwpg || true
      grep -q wwpg /etc/fstab || echo 'LABEL=wwpg /var/lib/wwpg ext4 defaults,nofail 0 2' >> /etc/fstab
      install -d -m 0700 /etc/wrenchwell
      # Gate 4 (CSE-D-2): the role assignment can take minutes to apply; retry, and never start PostgreSQL without a real password
      i=0
      while :; do
        TOKEN=$(curl -fsS --retry 5 --retry-delay 5 -H Metadata:true 'http://169.254.169.254/metadata/identity/oauth2/token?api-version=2018-02-01&resource=__VAULTRESOURCE__' | jq -r '.access_token // empty') || TOKEN=""
        if [ -n "$TOKEN" ] && [ "$TOKEN" != "null" ]; then
          PW=$(curl -fsS --retry 5 --retry-delay 5 -H "Authorization: Bearer $TOKEN" "https://__VAULT____KVDNS__/secrets/pg-admin-password?api-version=7.4" | jq -r '.value // empty') || PW=""
          if [ -n "$PW" ] && [ "$PW" != "null" ]; then break; fi
        fi
        i=$((i + 1)); if [ "$i" -ge 60 ]; then echo "ww-pg-start: no PostgreSQL password from Key Vault after 30 minutes; PostgreSQL not started" >&2; exit 1; fi
        sleep 30
      done
      umask 077
      printf '%s' "$PW" > /etc/wrenchwell/pg.pw
      unset PW TOKEN
      chmod 0400 /etc/wrenchwell/pg.pw
      docker rm -f wrenchwell-pg >/dev/null 2>&1 || true
      docker run -d --name wrenchwell-pg --restart unless-stopped -p 5432:5432 \
        -v /var/lib/wwpg:/var/lib/postgresql -v /etc/wrenchwell/pg.pw:/run/secrets/pg.pw:ro \
        -e POSTGRES_PASSWORD_FILE=/run/secrets/pg.pw -e POSTGRES_INITDB_ARGS='--auth-host=scram-sha-256 --data-checksums' \
        __IMAGE__
runcmd:
  - [ /usr/local/sbin/ww-pg-start ]
'''

resource kv 'Microsoft.KeyVault/vaults@2023-07-01' existing = { name: keyVaultName }

resource nic 'Microsoft.Network/networkInterfaces@2024-05-01' = {
  name: '${namePrefix}-pgvm-nic'
  location: location
  tags: tags
  properties: { ipConfigurations: [ { name: 'ip', properties: { subnet: { id: subnetId }, privateIPAllocationMethod: 'Dynamic' } } ] }
}

resource vm 'Microsoft.Compute/virtualMachines@2024-07-01' = {
  name: '${namePrefix}-pgvm'
  location: location
  tags: tags
  identity: { type: 'SystemAssigned' }
  properties: {
    hardwareProfile: { vmSize: vmSize }
    osProfile: {
      computerName: '${namePrefix}-pgvm'
      adminUsername: adminUsername
      customData: base64(replace(replace(replace(replace(cloudInit, '__VAULTRESOURCE__', uriComponent('https://${substring(kvDns, 1)}')), '__KVDNS__', kvDns), '__VAULT__', keyVaultName), '__IMAGE__', postgresImage))
      linuxConfiguration: {
        disablePasswordAuthentication: true
        ssh: { publicKeys: [ { path: '/home/${adminUsername}/.ssh/authorized_keys', keyData: sshPublicKey } ] }
      }
    }
    storageProfile: {
      // the newest patched Ubuntu 24.04 LTS marketplace image at creation (an OS image version, not a container tag)
      imageReference: { publisher: 'Canonical', offer: 'ubuntu-24_04-lts', sku: 'server', version: 'latest' }
      osDisk: { createOption: 'FromImage', managedDisk: { storageAccountType: 'Premium_LRS' } }
      dataDisks: [ { lun: 0, createOption: 'Empty', diskSizeGB: dataDiskGb, managedDisk: { storageAccountType: 'Premium_LRS' } } ]
    }
    networkProfile: { networkInterfaces: [ { id: nic.id } ] }
  }
}

// code review (CR2-5): the VM identity reads only the administrator password (per-secret role, like the app and tools identities)
resource pgAdminSecret 'Microsoft.KeyVault/vaults/secrets@2023-07-01' existing = {
  parent: kv
  name: 'pg-admin-password'
}

resource read 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(kv.id, vm.id, secretsUser)
  scope: pgAdminSecret
  properties: { roleDefinitionId: secretsUser, principalId: vm.identity.principalId, principalType: 'ServicePrincipal' }
}

output host string = nic.properties.ipConfigurations[0].properties.privateIPAddress
