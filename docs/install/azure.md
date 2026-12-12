# Installing Wrenchwell on Azure

**For:** an adopter who installs Wrenchwell in their own Azure subscription. **Run 18 (roadmap E1, workstream D).** The kit is `deploy/azure` (Bicep templates, `install.ps1` and `install.sh`). **It was proven by template build, lint and dry runs with FAKE inputs only; it has never been deployed by the project** (docs/install/kit-verification.md lists what is still owed to a live deployment). No price is given here: see section 9 for where to look.

## 1. What gets created

| Piece | Azure service | Notes |
|---|---|---|
| Web entry | Azure Front Door (Standard) | HTTPS only, TLS 1.2+, managed certificate for your host name; the only public entry |
| Web proxy | Container Apps app `<prefix>-web` (Caddy, edge mode) | serves the web app, forwards /api to the API; refuses requests that did not come through your Front Door (`X-Azure-FDID`) |
| API | Container Apps app `<prefix>-api` | internal only; 1 to `apiMaxReplicas` copies (docs/install/scaling.md) |
| Worker | Container Apps app `<prefix>-worker` | exactly one copy |
| Tools | Container Apps job `<prefix>-tools` | bootstrap-managed, migrate, bootstrap-verify, bootstrap-admin, files-archive, backup-put ... on demand |
| Database | Azure Database for PostgreSQL flexible server, version 18 | private access only (no public endpoint), TLS required and verified; or the VM fallback (section 8) |
| Secrets | Key Vault | the four database passwords; mounted into the apps as files |
| Files and backups | Storage account: containers `wrenchwell-files`, `wrenchwell-backups` (versioning, soft delete); Azure Files share `wrenchwell-keys` | Storage:Provider AzureBlob (docs/install/storage.md); the key ring share is shared by every copy |
| Images | Container registry | the release images are pushed by the install script; apps pull with the managed identity |
| Identity | two user-assigned managed identities: the apps identity (API, Worker, web) and the tools identity (tools job); the PostgreSQL VM fallback has its own system identity | each reads only its own Key Vault secrets (per-secret roles), pulls images and reads and writes its blob containers; no keys or passwords for these |
| Logs | Log Analytics | container stdout (JSON); the product never logs secrets |
| Network | one virtual network | subnets for Container Apps, the database and the VM fallback |

## 2. Prerequisites
- An Azure subscription where you may create resource groups and role assignments (Owner, or Contributor plus User Access Administrator).
- **The Azure CLI** (`az`, with Bicep: `az bicep install`), signed in by you: `az login`, then `az account set --subscription <id>`. The install script never signs in and never asks for your Azure password.
- **Docker** (to load the release tarball and push it to your registry) and the release tarball `wrenchwell-images-<version>.tar`.
- PowerShell 5.1 or later (`install.ps1`) or bash with python3 (`install.sh`, for example in Azure Cloud Shell, where az and python3 are present; Docker is not, so push the images from a machine that has it).
- A DNS name you control for users (for example `cmms.example.com`).
- **PostgreSQL 18.6 or later must be available to you.** The Azure "Supported versions of PostgreSQL in Azure Database for PostgreSQL flexible server" page (learn.microsoft.com/en-us/azure/postgresql/configure-maintain/concepts-supported-versions, page updated 2026-12-07) says for PostgreSQL 18: "The current minor release is 18.6" and "New servers are created with this minor version"; it states no regional limit for version 18 (one limitation: `io_method = io_uring` cannot be set, which Wrenchwell does not use). **Status: documentation read on 2026-12-08, not verified by deployment.** If your region or subscription does not offer it, use the fallback: `postgresMode` = `vm` (section 8). Both clouds side by side: [managed-postgres-versions.md](managed-postgres-versions.md).

## 3. Install
1. Copy `deploy/azure/main.parameters.example.json` to a file outside the repository and fill it: `namePrefix`, `location`, `publicHostname`, `imageTag` (the release tag), `postgresMode` (`flexible`), `apiMinReplicas` (1 at the first install), `apiMaxReplicas`, `defaultOrganization`. Never put a password in it: the script refuses a file that holds one.
2. Dry run first (nothing is called, nothing is created):
   `.\deploy\azure\install.ps1 -ParametersFile <file> -ResourceGroup <rg> -SubscriptionId <id> -WhatIf`
   or `bash deploy/azure/install.sh --parameters-file <file> --resource-group <rg> --subscription <id> --dry-run`.
   It checks every input, builds the template when the bicep CLI is found and prints the plan.
3. Install: the same command without the dry-run switch, plus `-ReleaseTarball <tar>` / `--release-tarball <tar>`. The script:
   creates the resource group; generates the four database passwords (never shown); shows the Azure **what-if** of phase 1
   (infrastructure and registry) and asks you to type **yes**; deploys it; loads and pushes the images; shows the what-if of phase 2
   (apps and Front Door) and asks again; deploys it; runs the tools job: `bootstrap-managed --create-database` (the database roles
   without a superuser, docs/install/database-bootstrap.md), `migrate`, `bootstrap-verify` (every line must say PASS).
4. Non-interactive runs are refused unless they are dry runs (a deployment always needs a typed yes).

## 4. DNS, first start and first administrator (steps 5 to 7)
5. The script prints two DNS records: a TXT record `_dnsauth.<your host>` with the validation token, and a CNAME from your host to the Front Door endpoint. Add both; Front Door then issues the certificate (it can take a while).
6. Check: `https://<your host>/healthz` answers `{"status":"healthy"}`; the About page later names the storage provider "Azure Blob storage".
7. **First administrator** (once): set the tools command line, start the job, then set it back (the script prints these three commands):
   `az containerapp job update --name <prefix>-tools --resource-group <group> --container-name tools --args "bootstrap-admin --org <code> --org-name '<name>' --time-zone <zone> --email <you> --link-file /data/keys/first-admin-link.txt"`,
   then `az containerapp job start --name <prefix>-tools --resource-group <group>`, then the update again with `--args bootstrap-verify`.
   The whole tools command line is **one** `--args` value: the job's shell splits it (az would read a separate `--org` as its own option), and a start with overrides would replace the job's settings, so the job always starts without them. The value is read by the job's shell as your own command line (code review CR2-6): put a name with spaces in single quotes, and a name with an apostrophe in double quotes with the whole value in single quotes (for example `--args 'bootstrap-admin --org obm --org-name "O'\''Brien Mechanical" ...'` in bash); never paste text you did not write into it.
   The invitation link is written to the key share; download it (`az storage file download` on share `wrenchwell-keys`), **delete it from the share at once**, and open it. It is a one-time credential.

## 5. Backup and restore
- **Database:** the flexible server's automated backups (retention `postgresBackupRetentionDays`, default 14 days) and point-in-time restore are the primary database backup. Restore creates a new server: restore it, then point `WW_Db__Host` of the apps and job at it (a template update with the new host).
- **Stored files:** blob versioning and soft delete are on (30 days). For a portable copy run the tools job `files-archive --out <path>` and `backup-put --from <folder>` (docs/install/storage.md section 4); restore with `backup-get` and `files-restore`.
- **The key ring:** the `wrenchwell-keys` share (share soft delete on). Back it up with Azure Backup for Azure Files or copy it; without it stored secrets (mail and sign-in provider settings) cannot be read.
- Rehearse a restore before going live (docs/runbooks/restore.md describes the checks).

## 6. Upgrade and rollback
- **Upgrade:** run the install script again with the new `imageTag` and the new release tarball. The script finds the existing Key Vault and **keeps the stored passwords and edge key** (it never rotates them; Gate 4, CSE-D-3). On a rerun or upgrade the person running it needs the **Key Vault Secrets Officer** role on that vault (data plane) to read them: if the vault or its secrets cannot be read, the script stops and changes nothing; it never generates new passwords in place of ones it could not read (code review CR2-2). Read the what-if: it shows the image change, and it cannot show secure values (the passwords are unchanged). **Safe order (review fix round 2):** on a rerun the script pushes the new images, moves only the tools job to the new image (`az containerapp job update --image`) and runs `bootstrap-managed`, `migrate` and `bootstrap-verify` with it, and only then deploys phase 2, which rolls the apps to the new image, so no new application code runs against an older schema. Migrations are additive (docs/runbooks/upgrade.md).
- **Rollback:** set `imageTag` back and redeploy phase 2. A database that was migrated forward is not migrated back: restore the point-in-time backup taken before the upgrade if the old release must run on old data.
- Container Apps keeps the previous revision; `az containerapp revision list` shows them.

## 7. Scaling
API copies scale between `apiMinReplicas` and `apiMaxReplicas` by concurrent requests; the request limits are set per copy from the intended totals (`authRequestsTotal`, `anonymousRequestsTotal`; docs/install/scaling.md 3.3). The Worker stays one copy. A bigger database: change `postgresSkuName` / `postgresSkuTier` and redeploy (the what-if shows it).

## 8. PostgreSQL on a VM (fallback, `postgresMode` = `vm`)
Use it only when the flexible server does not offer PostgreSQL 18.6 or later to you. A private Ubuntu VM (no public IP) runs `postgres:18.6` in a container with its data on a managed disk; it reads its password from Key Vault with its own identity at first boot. Give `postgresVmSshPublicKey` (a public key) for maintenance through a bastion or VPN. **You** then own the operating system patches, the PostgreSQL minor upgrades and the database backups (scripts/ops/backup with `--pg-container` on the VM), and TLS between the apps and the VM is not verified (traffic stays inside the virtual network). The tools job still runs `bootstrap-managed` (it works with a superuser too).

## 9. Cost drivers (no prices here)
The main drivers are: the PostgreSQL compute tier and size (and high availability, which doubles the compute), its storage and backup retention; the Container Apps vCPU and memory seconds (API copies above one, the always-on Worker and web); Front Door (base fee, requests and data out); the storage account (stored files, versions kept by soft delete, the backups container); Log Analytics ingestion and retention; the container registry tier. Use the Azure Pricing Calculator (azure.microsoft.com/pricing/calculator) and Cost Management for your region and currency; prices change and are not repeated here.

## 10. Troubleshooting
| Symptom | Look at |
|---|---|
| The script says INVALID | each line names the input; fix the parameter file |
| REFUSED: not signed in | `az login`, `az account set --subscription <id>` |
| what-if fails on a role assignment | your account needs User Access Administrator (or Owner) |
| Front Door answers 404 or a certificate error | the TXT and CNAME records (section 4); certificate issuance can take a while |
| The web app answers 403 | requests must come through Front Door; `WW_EDGE_FDID` must equal the profile's Front Door id |
| The API does not start: "missing settings" | the app's log stream (`az containerapp logs show`); the setting is named, never its value |
| bootstrap-verify shows FAIL | the failing line names the role or table; see docs/install/database-bootstrap.md |
| Stored files cannot be read | the managed identity's role on the storage account (Storage Blob Data Contributor) |
| Stored secrets cannot be read after a redeploy | the key share was replaced or emptied; restore it (section 5) |
| PostgreSQL 18 is not offered in your region | `postgresMode` = `vm` (section 8) |
