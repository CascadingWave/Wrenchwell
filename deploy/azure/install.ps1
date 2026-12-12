<#
.SYNOPSIS
  Install Wrenchwell on Azure (Container Apps, PostgreSQL 18, Key Vault, blob storage, Front Door) from the release images.
.DESCRIPTION
  Run 18 R3 (roadmap E1). Reads a parameter file (main.parameters.example.json is the template), checks every input, shows the
  Azure what-if, and deploys ONLY after you type "yes". Two phases: infrastructure first (with the container registry), then the
  release images are pushed, then the apps and Front Door. Then the tools job runs bootstrap-managed, migrate and bootstrap-verify.
  You sign in yourself first (az login, az account set); this script never signs in, never asks for a password and never prints one:
  the four database passwords are generated here, passed to Azure in a temporary parameter file readable only by you (deleted at
  the end) and stored only in Key Vault.
  -WhatIf is a dry run: it checks the inputs (and builds the template when the bicep CLI is found) and prints every planned step
  ("PLAN: ...") without calling Azure, Docker or anything else. Exit codes: 0 done, 2 invalid input, 3 refused, 1 a step failed.
.EXAMPLE
  .\deploy\azure\install.ps1 -ParametersFile .\my.parameters.json -ResourceGroup rg-wrenchwell -SubscriptionId <guid> -WhatIf
.EXAMPLE
  .\deploy\azure\install.ps1 -ParametersFile .\my.parameters.json -ResourceGroup rg-wrenchwell -SubscriptionId <guid> -ReleaseTarball .\wrenchwell-images-1.0.0.tar
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$ParametersFile,
    [string]$ResourceGroup,
    [string]$SubscriptionId,
    [string]$ReleaseTarball,
    [switch]$NonInteractive,
    [string]$BicepPath,
    [int]$ToolsTimeoutMinutes = 60
)
$ErrorActionPreference = 'Stop'
$dryRun = [bool]$WhatIfPreference
$here = $PSScriptRoot
$template = Join-Path $here 'main.bicep'
$secretShown = '<generated, not shown>'
$problems = New-Object System.Collections.Generic.List[string]
function Invalid([string]$m) { $problems.Add($m) }
if ($ToolsTimeoutMinutes -lt 1 -or $ToolsTimeoutMinutes -gt 720) { Invalid '-ToolsTimeoutMinutes must be a whole number from 1 to 720' }
function Plan([string]$m) { Write-Output "PLAN: $m" }

# ------------------------------------------------------------------ inputs
if ($NonInteractive -and -not $dryRun) { Write-Output 'REFUSED: a deployment needs an interactive "yes"; run without -NonInteractive, or add -WhatIf for a dry run.'; exit 3 }
$p = $null
if ([string]::IsNullOrWhiteSpace($ParametersFile)) { Invalid 'ParametersFile is required (copy deploy/azure/main.parameters.example.json and fill it).' }
elseif (-not (Test-Path -LiteralPath $ParametersFile -PathType Leaf)) { Invalid 'ParametersFile does not exist.' }
else {
    try { $p = (Get-Content -LiteralPath $ParametersFile -Raw | ConvertFrom-Json).parameters } catch { Invalid 'ParametersFile is not valid JSON.' }
    if ($null -eq $p) { Invalid 'ParametersFile has no "parameters" object.' }
}
function Value([string]$name) { if ($null -ne $p -and $p.PSObject.Properties[$name]) { return $p.$name.value } return $null }

if ($null -ne $p) {
    foreach ($n in $p.PSObject.Properties.Name) {
        if ($n -match '(?i)password|secret|connectionstring|accountkey|apikey|privatekey|token|credential') { Invalid "$n must not be in a parameter file: the script generates the passwords and stores them only in Key Vault." }
    }
    $prefix = [string](Value 'namePrefix')
    if ($prefix -notmatch '^[a-z][a-z0-9]{2,11}$') { Invalid 'namePrefix must be 3 to 12 lower-case letters or digits, starting with a letter.' }
    $location = [string](Value 'location')
    if ($location -notmatch '^[a-z][a-z0-9]{2,30}$') { Invalid 'location must be an Azure region name such as eastus.' }
    $hostName = [string](Value 'publicHostname')
    if ($hostName -notmatch '^(?=.{4,253}$)([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}$') { Invalid 'publicHostname must be a lower-case DNS host name such as cmms.example.com.' }
    $tag = [string](Value 'imageTag')
    if ($tag -notmatch '^[0-9A-Za-z][0-9A-Za-z._-]{0,63}$' -or $tag -eq 'latest') { Invalid 'imageTag must be the release tag (never latest).' }
    $mode = Value 'postgresMode'; if ($null -eq $mode) { $mode = 'flexible' }
    if ($mode -notin @('flexible', 'vm')) { Invalid 'postgresMode must be flexible or vm.' }
    if ($mode -eq 'vm' -and ([string](Value 'postgresVmSshPublicKey')) -notmatch '^(ssh-ed25519|ssh-rsa|ecdsa-sha2-nistp256) ') { Invalid 'postgresVmSshPublicKey (an SSH public key) is required when postgresMode is vm.' }
    $min = Value 'apiMinReplicas'; if ($null -eq $min) { $min = 1 }
    $max = Value 'apiMaxReplicas'; if ($null -eq $max) { $max = 3 }
    if (-not ($min -is [int] -or $min -is [long]) -or -not ($max -is [int] -or $max -is [long]) -or $min -lt 1 -or $max -gt 10 -or $max -lt $min) {
        Invalid 'apiMinReplicas and apiMaxReplicas must be whole numbers with 1 <= apiMinReplicas <= apiMaxReplicas <= 10.'
    }
}
if ($ResourceGroup -notmatch '^[-\w.()]{1,89}[-\w()]$') { Invalid 'ResourceGroup must be a resource group name (letters, digits, - _ . ( ), up to 90).' }
if ($SubscriptionId -notmatch '^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$') { Invalid 'SubscriptionId must be a subscription id (GUID).' }
if ($ReleaseTarball -and -not (Test-Path -LiteralPath $ReleaseTarball -PathType Leaf)) { Invalid 'ReleaseTarball does not exist.' }
if (-not $dryRun -and -not $ReleaseTarball) { Invalid 'ReleaseTarball (wrenchwell-images-<version>.tar) is required for a deployment.' }

if ($problems.Count -gt 0) { foreach ($m in $problems) { Write-Output "INVALID: $m" }; exit 2 }

$tarText = if ($ReleaseTarball) { $ReleaseTarball } else { '<release tarball>' }
$common = "--resource-group $ResourceGroup --template-file deploy/azure/main.bicep --parameters @$ParametersFile --parameters @<temporary secure parameter file: four passwords $secretShown>"

# ------------------------------------------------------------------ dry run: the plan only
if ($dryRun) {
    $bicep = if ($BicepPath) { $BicepPath } else { (Get-Command bicep -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source) }
    if ($bicep -and (Test-Path -LiteralPath $bicep)) {
        $out = Join-Path ([IO.Path]::GetTempPath()) ("ww-bicep-" + [Guid]::NewGuid().ToString('N') + '.json')
        & $bicep build $template --outfile $out 2>&1 | ForEach-Object { Write-Output "CHECK: $_" }
        $ok = ($LASTEXITCODE -eq 0); Remove-Item -LiteralPath $out -ErrorAction SilentlyContinue -WhatIf:$false
        if (-not $ok) { Write-Output 'INVALID: the template does not build (bicep build).'; exit 2 }
        Write-Output 'CHECK: bicep build deploy/azure/main.bicep: ok'
    } else { Write-Output 'CHECK: bicep CLI not found; the template is built by az during a real deployment.' }
    Write-Output "Inputs are valid. Resource group $ResourceGroup, region $location, prefix $prefix, PostgreSQL mode $mode, API copies $min to $max."
    Plan "az account show --subscription $SubscriptionId (you sign in yourself beforehand: az login; this script never signs in)"
    Plan "az group create --name $ResourceGroup --location $location --subscription $SubscriptionId   (an empty resource group; created before the first yes)"
    Plan "generate four database passwords (32 letters and digits each) on the first install only: $secretShown; a rerun or upgrade finds them in the existing Key Vault and reuses them (never rotated by this script)"
    Plan "generate the Front Door edge key (X-WW-Edge-Key, edgeKey) on the first install only: $secretShown; reused on a rerun"
    Plan "az deployment group what-if $common --parameters deployApps=false   (phase 1: infrastructure and the container registry)"
    Plan 'ask for an explicit "yes" before anything is created'
    Plan "az deployment group create $common --parameters deployApps=false   (phase 1)"
    Plan "docker load -i $tarText; az acr login --name <registry>; docker tag and docker push wrenchwell/api, worker, web:$tag to <registry>   (images before apps)"
    Plan "az deployment group what-if $common --parameters deployApps=true   (phase 2: Container Apps and Front Door), then ask again"
    Plan "az deployment group create $common --parameters deployApps=true   (phase 2)"
    Plan 'az containerapp job update --name <prefix>-tools --container-name tools --args ''<step>'', then job start (no overrides), for bootstrap-managed --create-database, then migrate, then bootstrap-verify (each waited for)'
    Plan 'print the DNS records for Front Door (TXT _dnsauth, CNAME) and the bootstrap-admin command for the first administrator'
    Write-Output 'DRY RUN complete: nothing was deployed and nothing was signed in.'
    exit 0
}

# ------------------------------------------------------------------ real deployment
function Need([string]$cmd) { if (-not (Get-Command $cmd -ErrorAction SilentlyContinue)) { Write-Output "REFUSED: $cmd is not installed."; exit 3 } }
Need az; Need docker
function Az([string[]]$a) { & az @a; if ($LASTEXITCODE -ne 0) { throw "az $($a[0]) $($a[1]) failed (exit $LASTEXITCODE)" } }
function NewPassword { $c = [char[]]'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789'; $b = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); -join ($b | ForEach-Object { $c[$_ % $c.Length] }) }
function Confirm-Deployment([string]$what) { $answer = Read-Host "Type yes to $what"; if ($answer -ne 'yes') { Write-Output 'REFUSED: you did not type yes; nothing more was changed.'; exit 3 } }

$secureFile = Join-Path ([IO.Path]::GetTempPath()) ("ww-secure-" + [Guid]::NewGuid().ToString('N') + '.json')
try {
    $account = & az account show --subscription $SubscriptionId --query id -o tsv 2>$null
    if ($LASTEXITCODE -ne 0 -or -not $account) { Write-Output 'REFUSED: not signed in to that subscription. Run az login and az account set first.'; exit 3 }
    # Gate 4 (CSE-D-3): a rerun or upgrade reuses the secrets already in this resource group's Key Vault (the database roles hold them;
    # rotating them here would lock the apps out until bootstrap-managed ran again); only a first install generates new ones
    $existing = @{}
    # code review (CR2-2): a failed read never becomes a new password. The vault lookup and the list of secret names must succeed; a
    # listed secret must be read; only a secret that is not in the vault is generated. A rerun needs Key Vault Secrets Officer on the vault.
    $vault = & az keyvault list --resource-group $ResourceGroup --subscription $SubscriptionId --query '[0].name' -o tsv
    if ($LASTEXITCODE -ne 0) { throw "could not look up the Key Vault in $ResourceGroup" }
    if ($vault) {
        $names = @(& az keyvault secret list --vault-name $vault --query '[].name' -o tsv)
        if ($LASTEXITCODE -ne 0) { throw "could not list the secrets in Key Vault $vault (a rerun needs the Key Vault Secrets Officer role on it: docs/install/azure.md)" }
        foreach ($pair in @(@('pgAdminPassword', 'pg-admin-password'), @('ownerPassword', 'ww-owner-password'), @('appPassword', 'ww-app-password'), @('operatorPassword', 'ww-operator-password'), @('edgeKey', 'edge-key'))) {
            if ($names -notcontains $pair[1]) { continue }
            $value = & az keyvault secret show --vault-name $vault --name $pair[1] --query value -o tsv
            if ($LASTEXITCODE -ne 0 -or -not $value) { throw "could not read Key Vault secret $($pair[1])" }
            $existing[$pair[0]] = $value
        }
        Write-Output "Existing Key Vault found: $($existing.Count) of 5 secrets kept, the others generated."
    }
    $parameters = @{}
    foreach ($n in 'pgAdminPassword', 'ownerPassword', 'appPassword', 'operatorPassword', 'edgeKey') { $parameters[$n] = @{ value = $(if ($existing.ContainsKey($n)) { $existing[$n] } else { NewPassword }) } }
    $secure = @{ contentVersion = '1.0.0.0'; parameters = $parameters }
    $existing = $null
    New-Item -ItemType File -Path $secureFile -Force | Out-Null
    $acl = New-Object Security.AccessControl.FileSecurity; $acl.SetAccessRuleProtection($true, $false)
    $acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule([Security.Principal.WindowsIdentity]::GetCurrent().Name, 'FullControl', 'Allow')))
    Set-Acl -LiteralPath $secureFile -AclObject $acl
    [IO.File]::WriteAllText($secureFile, ($secure | ConvertTo-Json -Depth 5))
    $params = @('--resource-group', $ResourceGroup, '--template-file', $template, '--parameters', "@$ParametersFile", '--parameters', "@$secureFile", '--subscription', $SubscriptionId)

    Az @('group', 'create', '--name', $ResourceGroup, '--location', $location, '--subscription', $SubscriptionId, '-o', 'none')
    $job = "$prefix-tools"
    # review fix round 2 (D): on a rerun or upgrade the tools job moves to the new image and migrates BEFORE phase 2 rolls the apps
    $existingJob = & az containerapp job list --resource-group $ResourceGroup --subscription $SubscriptionId --query "[?name=='$job'].name" -o tsv
    if ($LASTEXITCODE -ne 0) { throw 'looking up the tools job failed' }
    function Invoke-ToolsStep {
        foreach ($step in @('bootstrap-managed --create-database', 'migrate', 'bootstrap-verify')) {
            Write-Output "tools: $step"
            # code review (CR1-3): the tools command line is ONE --args value (the job's shell splits it), set on the stored job, then the job
            # starts with no overrides (a start override builds a new container and replaces its settings)
            Az @('containerapp', 'job', 'update', '--name', $job, '--resource-group', $ResourceGroup, '--container-name', 'tools', '--args', $step, '-o', 'none')
            $exec = & az containerapp job start --name $job --resource-group $ResourceGroup --query name -o tsv
            if ($LASTEXITCODE -ne 0 -or -not $exec) { throw "tools $step did not start" }
            Write-Output "  started execution $exec; waiting for it to finish (at most $ToolsTimeoutMinutes minutes)"
            # review fix O6 (parity with AWS): the script itself waits for the execution and stops unless it Succeeded
            $deadline = (Get-Date).AddMinutes($ToolsTimeoutMinutes)
            while ($true) {
                $status = & az containerapp job execution show --name $job --resource-group $ResourceGroup --job-execution-name $exec --query properties.status -o tsv
                if ($LASTEXITCODE -ne 0) { throw "reading tools execution $exec failed" }
                if ($status -eq 'Succeeded') { Write-Output "  $exec Succeeded"; break }
                if ($status -in 'Failed', 'Stopped', 'Degraded') { throw "tools ${step}: execution $exec ended $status (az containerapp job logs show --name $job --resource-group $ResourceGroup --execution $exec)" }
                if ((Get-Date) -gt $deadline) { throw "tools ${step}: execution $exec still $status after $ToolsTimeoutMinutes minutes (-ToolsTimeoutMinutes)" }
                Start-Sleep -Seconds 15
            }
        }
    }
    Az (@('deployment', 'group', 'what-if') + $params + @('--parameters', 'deployApps=false'))
    Confirm-Deployment 'create the infrastructure shown above'
    $infra = & az deployment group create @params --parameters deployApps=false --query properties.outputs -o json | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0) { throw 'phase 1 deployment failed' }
    $registry = $infra.registryLoginServer.value
    Az @('acr', 'login', '--name', $infra.registryName.value)
    & docker load -i $ReleaseTarball; if ($LASTEXITCODE -ne 0) { throw 'docker load failed' }
    foreach ($img in 'api', 'worker', 'web') {
        & docker tag "wrenchwell/${img}:$tag" "$registry/wrenchwell/${img}:$tag"; if ($LASTEXITCODE -ne 0) { throw "docker tag $img failed" }
        & docker push "$registry/wrenchwell/${img}:$tag"; if ($LASTEXITCODE -ne 0) { throw "docker push $img failed" }
    }
    if ($existingJob) {
        Write-Output 'The tools job exists (rerun or upgrade): it moves to the new image and migrates before the apps roll.'
        Az @('containerapp', 'job', 'update', '--name', $job, '--resource-group', $ResourceGroup, '--container-name', 'tools', '--image', "$registry/wrenchwell/api:$tag", '-o', 'none')
        Invoke-ToolsStep
    }
    Az (@('deployment', 'group', 'what-if') + $params + @('--parameters', 'deployApps=true'))
    Confirm-Deployment 'create or update the apps and Front Door shown above'
    $apps = & az deployment group create @params --parameters deployApps=true --query properties.outputs -o json | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0) { throw 'phase 2 deployment failed' }
    if ($apps.toolsJobName.value -ne $job) { throw "the tools job is not named $job" }
    if (-not $existingJob) { Invoke-ToolsStep }
    Write-Output ''
    Write-Output 'Installed. Next (docs/install/azure.md steps 6 and 7):'
    Write-Output "  DNS: TXT _dnsauth.$hostName = $($apps.domainValidationToken.value)   and   CNAME $hostName -> $($apps.frontDoorEndpoint.value)"
    Write-Output "  First administrator: az containerapp job update --name $($apps.toolsJobName.value) --resource-group $ResourceGroup --container-name tools --args `"bootstrap-admin --org <code> --org-name '<name>' --time-zone <zone> --email <you> --link-file /data/keys/first-admin-link.txt`""
    Write-Output "    then: az containerapp job start --name $($apps.toolsJobName.value) --resource-group $ResourceGroup   (then download the link from the key share and delete it at once: docs/install/azure.md section 4)"
    Write-Output "    then: az containerapp job update --name $($apps.toolsJobName.value) --resource-group $ResourceGroup --container-name tools --args bootstrap-verify"
    exit 0
}
catch { Write-Output "FAILED: $($_.Exception.Message)"; exit 1 }
finally { if (Test-Path -LiteralPath $secureFile) { Remove-Item -LiteralPath $secureFile -Force } }
