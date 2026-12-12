<#
.SYNOPSIS
  Install Wrenchwell on AWS (ECS Fargate, RDS for PostgreSQL 18, Secrets Manager, S3, EFS, ALB with ACM) from the release images.
.DESCRIPTION
  Run 18 R4 (roadmap E1); the same behaviour as deploy/azure/install.ps1. Reads a variables file (terraform.tfvars.example.json is the
  template), checks every input, shows the Terraform plan, and applies ONLY after you type "yes". Two phases: infrastructure first
  (registries, database, buckets, empty secrets, certificate), then the passwords are put into Secrets Manager and the release images
  are pushed, then the services and the HTTPS listener. Then the tools task runs bootstrap-managed, migrate and bootstrap-verify.
  You sign in yourself first (for example aws sso login, or your usual profile); this script never signs in, never asks for a password
  and never prints one: the database passwords are generated here and put into Secrets Manager from a file readable only by you
  (deleted at the end); they are never Terraform variables, so they are never in the plan or the state.
  -WhatIf is a dry run: it checks the inputs and prints every planned step ("PLAN: ...") without calling AWS, Terraform or Docker.
  Exit codes: 0 done, 2 invalid input, 3 refused, 1 a step failed.
.EXAMPLE
  .\deploy\aws\install.ps1 -VarFile .\my.tfvars.json -AccountId 000000000000 -WhatIf
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$VarFile,
    [string]$AccountId,
    [string]$ReleaseTarball,
    [switch]$NonInteractive,
    [int]$ToolsTimeoutMinutes = 60
)
$ErrorActionPreference = 'Stop'
$dryRun = [bool]$WhatIfPreference
$here = $PSScriptRoot
$secretShown = '<generated, not shown>'
$problems = New-Object System.Collections.Generic.List[string]
function Invalid([string]$m) { $problems.Add($m) }
if ($ToolsTimeoutMinutes -lt 1 -or $ToolsTimeoutMinutes -gt 720) { Invalid '-ToolsTimeoutMinutes must be a whole number from 1 to 720' }
function Plan([string]$m) { Write-Output "PLAN: $m" }

# ------------------------------------------------------------------ inputs
if ($NonInteractive -and -not $dryRun) { Write-Output 'REFUSED: a deployment needs an interactive "yes"; run without -NonInteractive, or add -WhatIf for a dry run.'; exit 3 }
$v = $null
if ([string]::IsNullOrWhiteSpace($VarFile)) { Invalid 'VarFile is required (copy deploy/aws/terraform.tfvars.example.json and fill it).' }
elseif (-not (Test-Path -LiteralPath $VarFile -PathType Leaf)) { Invalid 'VarFile does not exist.' }
else { try { $v = Get-Content -LiteralPath $VarFile -Raw | ConvertFrom-Json } catch { Invalid 'VarFile is not valid JSON.' } }
function Value([string]$name, $default = $null) { if ($null -ne $v -and $v.PSObject.Properties[$name]) { return $v.$name } return $default }

if ($null -ne $v) {
    foreach ($n in $v.PSObject.Properties.Name) {
        if ($n -match '(?i)password|secret|token|credential|connection_?string|access_?key|private_?key') { Invalid "$n must not be in a variables file: the script generates the passwords and puts them only into Secrets Manager." }
    }
    $prefix = [string](Value 'name_prefix' '')
    if ($prefix -notmatch '^[a-z][a-z0-9-]{2,11}$') { Invalid 'name_prefix must be 3 to 12 lower-case letters, digits or hyphens, starting with a letter.' }
    $region = [string](Value 'region' '')
    if ($region -notmatch '^[a-z]{2}(-gov)?-[a-z]+-\d$') { Invalid 'region must be an AWS region such as us-east-1.' }
    $hostName = [string](Value 'public_hostname' '')
    if ($hostName -notmatch '^(?=.{4,253}$)([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}$') { Invalid 'public_hostname must be a lower-case DNS host name such as cmms.example.com.' }
    $tag = [string](Value 'image_tag' '')
    if ($tag -notmatch '^[0-9A-Za-z][0-9A-Za-z._-]{0,63}$' -or $tag -match '^(?i)latest$') { Invalid 'image_tag must be the release tag (never latest).' }
    $mode = [string](Value 'postgres_mode' 'rds')
    if ($mode -notin @('rds', 'ec2')) { Invalid 'postgres_mode must be rds or ec2.' }
    if (-not ([string](Value 'postgres_engine_version' '18.6')).StartsWith('18.')) { Invalid 'postgres_engine_version must be a PostgreSQL 18 version (18.6 or later).' }
    $min = Value 'api_min_count' 1; $max = Value 'api_max_count' 3
    if (-not ($min -is [int] -or $min -is [long]) -or -not ($max -is [int] -or $max -is [long]) -or $min -lt 1 -or $max -gt 10 -or $max -lt $min) {
        Invalid 'api_min_count and api_max_count must be whole numbers with 1 <= api_min_count <= api_max_count <= 10.'
    }
}
if ($AccountId -notmatch '^\d{12}$') { Invalid 'AccountId must be the 12-digit AWS account id the deployment is for.' }
if ($ReleaseTarball -and -not (Test-Path -LiteralPath $ReleaseTarball -PathType Leaf)) { Invalid 'ReleaseTarball does not exist.' }
if (-not $dryRun -and -not $ReleaseTarball) { Invalid 'ReleaseTarball (wrenchwell-images-<version>.tar) is required for a deployment.' }
if ($problems.Count -gt 0) { foreach ($m in $problems) { Write-Output "INVALID: $m" }; exit 2 }

$tarText = if ($ReleaseTarball) { $ReleaseTarball } else { '<release tarball>' }
$images = if ($mode -eq 'ec2') { 'api, worker, web and postgres:18.6' } else { 'api, worker and web' }

# ------------------------------------------------------------------ dry run: the plan only
if ($dryRun) {
    Write-Output "Inputs are valid. Account $AccountId, region $region, prefix $prefix, PostgreSQL mode $mode, API copies $min to $max."
    Plan "aws sts get-caller-identity (must be account $AccountId; you sign in yourself beforehand; this script never signs in)"
    Plan "terraform -chdir=deploy/aws init"
    Plan "terraform -chdir=deploy/aws plan -var-file=$VarFile -var enable_apps=false   (phase 1: infrastructure, registries, empty secrets, certificate)"
    Plan 'ask for an explicit "yes" before anything is created, then terraform -chdir=deploy/aws apply of that plan (enable_apps=false, phase 1)'
    Plan "generate the database passwords on the first install only (32 letters and digits each): $secretShown; a rerun or upgrade finds them stored and reuses them (never rotated by this script); aws secretsmanager put-secret-value --secret-id $prefix/ww-owner-password, ww-app-password, ww-operator-password$(if ($mode -eq 'ec2') { ', pg-admin-password' }) --secret-string file://<temporary file readable only by you>"
    Plan "put the region's public RDS certificate bundle into $prefix/rds-ca-bundle (TLS VerifyFull)"
    Plan "docker load -i $tarText; aws ecr get-login-password | docker login; docker tag and docker push the release images ($images) to the kit's ECR repositories   (images before services)"
    Plan 'print the ACM validation CNAME records; add them and type yes when they exist'
    Plan "terraform -chdir=deploy/aws plan -var-file=$VarFile -var enable_apps=true   (phase 2: ECS services, HTTPS listener, tools task); ask again, then terraform -chdir=deploy/aws apply of that plan (enable_apps=true)"
    Plan 'aws ecs run-task (tools) bootstrap-managed --create-database: the roles without a superuser (waited for; exit code must be 0)'
    Plan 'aws ecs run-task (tools) migrate (waited for; exit code must be 0)'
    Plan 'aws ecs run-task (tools) bootstrap-verify: every line PASS (waited for; exit code must be 0)'
    Plan 'print the DNS record of your host name (CNAME to the load balancer) and the bootstrap-admin command for the first administrator'
    Write-Output 'DRY RUN complete: nothing was deployed and nothing was signed in.'
    exit 0
}

# ------------------------------------------------------------------ real deployment
foreach ($cmd in 'aws', 'terraform', 'docker') { if (-not (Get-Command $cmd -ErrorAction SilentlyContinue)) { Write-Output "REFUSED: $cmd is not installed."; exit 3 } }
function Invoke-Checked([string]$exe, [string[]]$a) { & $exe @a; if ($LASTEXITCODE -ne 0) { throw "$exe $($a[0]) failed (exit $LASTEXITCODE)" } }
function Get-RandomPassword { $c = [char[]]'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789'; $b = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); -join ($b | ForEach-Object { $c[$_ % $c.Length] }) }
function Confirm-Deployment([string]$what) { $answer = Read-Host "Type yes to $what"; if ($answer -ne 'yes') { Write-Output 'REFUSED: you did not type yes; nothing more was changed.'; exit 3 } }
function Write-PrivateFile([string]$path, [string]$text) {
    New-Item -ItemType File -Path $path -Force -WhatIf:$false | Out-Null
    $acl = New-Object Security.AccessControl.FileSecurity; $acl.SetAccessRuleProtection($true, $false)
    $acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule([Security.Principal.WindowsIdentity]::GetCurrent().Name, 'FullControl', 'Allow')))
    Set-Acl -LiteralPath $path -AclObject $acl -WhatIf:$false
    [IO.File]::WriteAllText($path, $text)
}

$tmp = Join-Path ([IO.Path]::GetTempPath()) ("ww-aws-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tmp -WhatIf:$false | Out-Null
$tf = @('-chdir=' + $here)
try {
    $who = & aws sts get-caller-identity --query Account --output text 2>$null
    if ($LASTEXITCODE -ne 0 -or $who -ne $AccountId) { Write-Output "REFUSED: not signed in to account $AccountId. Sign in first (for example aws sso login)."; exit 3 }
    $varPath = (Resolve-Path -LiteralPath $VarFile).Path
    Invoke-Checked terraform ($tf + @('init', '-input=false'))
    # review fix O1: a rerun or upgrade never plans the apps away. When the Terraform state already holds the ECS services, phase 1 keeps
    # them (enable_apps=true); a state that cannot be read stops the script (it never guesses "first install")
    $stateJson = & terraform @tf show -json
    if ($LASTEXITCODE -ne 0) { throw 'terraform show (reading the current state) failed' }
    $state = $stateJson | ConvertFrom-Json
    $appsExist = @($state.values.root_module.resources | Where-Object { $_.type -eq 'aws_ecs_service' }).Count -gt 0
    if ($appsExist) {
        # review fix round 2 (D): on a rerun or upgrade the services must not roll to the new image before the database is migrated: the
        # images are pushed first, the tools task alone moves to the new image and migrates, and only then the services roll (below)
        Write-Output 'The services already exist (rerun or upgrade): images first, then migrate with the new tools image, then the services.'
    }
    else {
        Invoke-Checked terraform ($tf + @('plan', '-input=false', "-var-file=$varPath", '-var', 'enable_apps=false', "-out=$tmp\phase1.plan"))
        Confirm-Deployment 'create the infrastructure in the plan above'
        Invoke-Checked terraform ($tf + @('apply', '-input=false', "$tmp\phase1.plan"))
    }
    $out = (& terraform @tf output -json) | ConvertFrom-Json
    $names = @('ww-owner-password', 'ww-app-password', 'ww-operator-password'); if ($mode -eq 'ec2') { $names += 'pg-admin-password' }
    foreach ($n in $names) {
        # Gate 4 (CSE-E-2): a password already stored is kept (a rerun or upgrade never rotates it; the database roles hold it)
        # scope 0 fix (F2033): only "no value yet" (ResourceNotFoundException) generates a password; any other error stops the script
        # (stderr is read with ErrorActionPreference Continue: under Stop, Windows PowerShell 5.1 turns the first stderr line into an exception)
        $previousEap = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
        try {
            $readErr = & aws secretsmanager get-secret-value --region $region --secret-id $out.secret_ids.value.$n --query VersionId --output text 2>&1 |
                Where-Object { $_ -is [System.Management.Automation.ErrorRecord] } | ForEach-Object { $_.ToString() }
            $readExit = $LASTEXITCODE
        }
        finally { $ErrorActionPreference = $previousEap }
        if ($readExit -eq 0) { Write-Output "  $n is already stored: kept"; continue }
        if (-not ((@($readErr) -join ' ') -match 'ResourceNotFoundException')) { throw "could not read whether $n is stored (not ResourceNotFoundException; nothing was changed)" }
        Write-PrivateFile "$tmp\$n" (Get-RandomPassword)
        Invoke-Checked aws @('secretsmanager', 'put-secret-value', '--region', $region, '--secret-id', $out.secret_ids.value.$n, '--secret-string', "file://$tmp\$n", '--output', 'text', '--query', 'VersionId')
        Remove-Item -LiteralPath "$tmp\$n" -Force -WhatIf:$false
    }
    Invoke-WebRequest -UseBasicParsing -OutFile "$tmp\rds-ca.pem" "https://truststore.pki.rds.amazonaws.com/$region/$region-bundle.pem"
    Invoke-Checked aws @('secretsmanager', 'put-secret-value', '--region', $region, '--secret-id', $out.secret_ids.value.'rds-ca-bundle', '--secret-string', "file://$tmp\rds-ca.pem", '--output', 'text', '--query', 'VersionId')
    $registry = ($out.ecr_repositories.value.api -split '/')[0]
    $loginPw = & aws ecr get-login-password --region $region
    $loginPw | & docker login --username AWS --password-stdin $registry; if ($LASTEXITCODE -ne 0) { throw 'docker login failed' }
    Invoke-Checked docker @('load', '-i', $ReleaseTarball)
    foreach ($img in 'api', 'worker', 'web') { Invoke-Checked docker @('tag', "wrenchwell/${img}:$tag", "$($out.ecr_repositories.value.$img):$tag"); Invoke-Checked docker @('push', "$($out.ecr_repositories.value.$img):$tag") }
    if ($mode -eq 'ec2') {
        # Gate 4 (CSE-E-3): the fallback instance is arm64 (Graviton); the tag is immutable, so an image already pushed is kept
        & aws ecr describe-images --region $region --repository-name "$prefix/postgres" --image-ids imageTag=18.6 --query 'imageDetails[0].imageTags' --output text 2>$null | Out-Null
        if ($LASTEXITCODE -ne 0) {
            Invoke-Checked docker @('pull', '--platform', 'linux/arm64', 'postgres:18.6')
            Invoke-Checked docker @('tag', 'postgres:18.6', "$($out.ecr_repositories.value.postgres):18.6")
            Invoke-Checked docker @('push', "$($out.ecr_repositories.value.postgres):18.6")
        }
    }
    function Invoke-ToolsStep {
        $out = (& terraform @tf output -json) | ConvertFrom-Json
        $net = "awsvpcConfiguration={subnets=[$($out.private_subnet_ids.value -join ',')],securityGroups=[$($out.app_security_group_id.value)],assignPublicIp=DISABLED}"
        foreach ($step in @(@('bootstrap-managed', '--create-database'), @('migrate'), @('bootstrap-verify'))) {
            $command = @($out.tools_command_prefix.value) + $step
            $overrides = @{ containerOverrides = @(@{ name = 'tools'; command = $command }) } | ConvertTo-Json -Depth 5 -Compress
            Write-PrivateFile "$tmp\overrides.json" $overrides
            Write-Output "tools: $($step -join ' ')"
            $task = & aws ecs run-task --region $region --cluster $out.cluster_name.value --task-definition "$prefix-tools" --launch-type FARGATE --network-configuration $net --overrides "file://$tmp\overrides.json" --query 'tasks[0].taskArn' --output text
            if ($LASTEXITCODE -ne 0 -or -not $task) { throw "tools $($step[0]) did not start" }
            # review fix O9a: aws ecs wait gives up after about 10 minutes; a migration can run longer, so poll until STOPPED with its own limit
            $deadline = (Get-Date).AddMinutes($ToolsTimeoutMinutes)
            while ($true) {
                $status = & aws ecs describe-tasks --region $region --cluster $out.cluster_name.value --tasks $task --query 'tasks[0].lastStatus' --output text
                if ($LASTEXITCODE -ne 0) { throw "describe-tasks for tools $($step[0]) failed" }
                if ($status -eq 'STOPPED') { break }
                if ((Get-Date) -gt $deadline) { throw "tools $($step[0]) still $status after $ToolsTimeoutMinutes minutes (-ToolsTimeoutMinutes; the task keeps running: see CloudWatch /$prefix/tools)" }
                Start-Sleep -Seconds 15
            }
            $code = & aws ecs describe-tasks --region $region --cluster $out.cluster_name.value --tasks $task --query 'tasks[0].containers[0].exitCode' --output text
            if ($code -ne '0') { throw "tools $($step[0]) ended with exit code $code (CloudWatch log group /$prefix/tools)" }
        }
    }
    if ($appsExist) {
        # scope 0 fix (F2034): Windows PowerShell 5.1 (and 7.x with Legacy argument passing) drops bare quotes, so they are escaped there;
        # PowerShell 7.3+ (Standard or Windows passing) quotes the argument itself
        $legacyArgs = $PSVersionTable.PSVersion -lt [version]'7.3' -or ((Get-Variable -Name PSNativeCommandArgumentPassing -ValueOnly -ErrorAction SilentlyContinue) -eq 'Legacy')
        Invoke-Checked terraform ($tf + @('plan', '-input=false', "-var-file=$varPath", '-var', 'enable_apps=true', $(if ($legacyArgs) { '-target=aws_ecs_task_definition.app[\"tools\"]' } else { '-target=aws_ecs_task_definition.app["tools"]' }), "-out=$tmp\tools.plan"))
        Confirm-Deployment 'move the tools task to the new image in the plan above (the services keep running the old one)'
        Invoke-Checked terraform ($tf + @('apply', '-input=false', "$tmp\tools.plan"))
        Invoke-ToolsStep
        Invoke-Checked terraform ($tf + @('plan', '-input=false', "-var-file=$varPath", '-var', 'enable_apps=true', "-out=$tmp\phase2.plan"))
        Confirm-Deployment 'roll the services to the new image in the plan above (the database is migrated)'
        Invoke-Checked terraform ($tf + @('apply', '-input=false', "$tmp\phase2.plan"))
    }
    else {
        Write-Output 'Add these DNS records so ACM can issue the certificate:'
        foreach ($r in $out.certificate_validation_records.value) { Write-Output "  $($r.type) $($r.name) -> $($r.value)" }
        Confirm-Deployment 'continue (the records exist and the certificate shows Issued, or will shortly)'
        Invoke-Checked terraform ($tf + @('plan', '-input=false', "-var-file=$varPath", '-var', 'enable_apps=true', "-out=$tmp\phase2.plan"))
        Confirm-Deployment 'create the services in the plan above'
        Invoke-Checked terraform ($tf + @('apply', '-input=false', "$tmp\phase2.plan"))
        Invoke-ToolsStep
    }
    Write-Output ''
    Write-Output 'Installed. Next (docs/install/aws.md section 4):'
    Write-Output "  DNS: CNAME $hostName -> $($out.load_balancer_dns_name.value)"
    Write-Output '  First administrator: run the tools task with bootstrap-admin --org <code> --org-name <name> --time-zone <zone> --email <you> --link-file /data/keys/first-admin-link.txt (aws.md section 4)'
    exit 0
}
catch { Write-Output "FAILED: $($_.Exception.Message)"; exit 1 }
finally { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue -WhatIf:$false }
