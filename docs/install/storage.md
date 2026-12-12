# File and backup storage: local volume, Azure Blob or S3

**For:** whoever installs or runs Wrenchwell. **Run 18 (E1b, FX18-13 to FX18-20).** The local volume stays the default; nothing changes for an existing installation that sets nothing new.

## 1. What is stored
Every uploaded or generated file (attachments, photos, documents, exports, report files, evidence packets) is one object. Its key is `{organization id}/{yyyy}/{mm}/{file id}`; the database row (`app.file_object`) holds its name, type, size and SHA-256. Signatures are stored in the database, not as files. The same key rule is used by every provider: the first part must be the organization id and every part may hold only letters, digits, dot, dash and underscore (no `..`), so one organization's key can never point into another's.

An S3-compatible endpoint other than AWS (`Storage:S3:ServiceUrl`) must honour conditional writes (`If-None-Match: *`); one that ignores it would let a second write replace a stored file (check your store's documentation; Gate 4, CSE-C-7). The Azure service address must be https (plain http is accepted only for a loopback emulator).

A stored file is never overwritten: a second write to the same key is refused (local volume: create-new; Azure: `If-None-Match: *`; S3: conditional write `If-None-Match: *`). Removing stored content happens only through the product's retention clearing of report exports.

## 2. Settings

| Setting (environment) | Local | AzureBlob | S3 |
|---|---|---|---|
| `WW_Storage__Provider` (setting `Storage:Provider`) | `Local` (default) | `AzureBlob` | `S3` |
| `WW_Files__Root` | required: the files volume | not used | not used |
| `WW_Storage__AzureBlob__ServiceUri` | - | `https://<account>.blob.core.windows.net` (with managed identity) | - |
| `WW_Storage__AzureBlob__ManagedIdentityClientId` | - | optional: a user-assigned identity's client id (empty: system-assigned) | - |
| `WW_Storage__AzureBlob__ConnectionStringFile` | - | optional instead of managed identity: a file holding a connection string | - |
| `WW_Storage__AzureBlob__Container` | - | required: the files container | - |
| `WW_Storage__AzureBlob__BackupContainer` | - | the backup container (separate) | - |
| `WW_Storage__S3__Bucket` | - | - | required: the files bucket |
| `WW_Storage__S3__BackupBucket` | - | - | the backup bucket (separate) |
| `WW_Storage__S3__Region` | - | - | the AWS region (or use ServiceUrl) |
| `WW_Storage__S3__ServiceUrl`, `WW_Storage__S3__ForcePathStyle` | - | - | an S3-compatible endpoint other than AWS |
| `WW_Storage__S3__AccessKeyIdFile`, `WW_Storage__S3__SecretAccessKeyFile` | - | - | optional: files holding a key pair (both or neither; empty: the default credential chain, for example the ECS task role) |

The API refuses to start and names the missing setting when a required one is absent (it never prints a value).

## 3. Secrets
- **Preferred: no secret at all.** Azure: give the Container Apps (API, Worker, tools job) a managed identity with the role *Storage Blob Data Contributor* on the two containers. AWS: give the ECS task role `s3:GetObject`, `s3:PutObject`, `s3:DeleteObject` on the files bucket, `s3:GetObject`, `s3:PutObject`, `s3:ListBucket` on the backup bucket.
- Otherwise the connection string or key pair lives in a **file** (a Key Vault or Secrets Manager secret mounted as a file), like every database password. The value is read once at start and is never logged, never shown on /about and never put in the diagnostic bundle.
- /about shows only the provider name (`Local`, `AzureBlob` or `S3`).
- Egress: the API and Worker contact the blob or S3 endpoint only when the provider selects it (docs/security/egress.md).

## 4. Backups
| | Local (compose) | AzureBlob / S3 (cloud) |
|---|---|---|
| Database | `scripts/ops/backup` (pg_dump in the backup folder) | the managed service's own automated backups and point-in-time restore are the primary database backup; `scripts/ops/backup` can still take a portable dump where pg_dump reaches the database |
| Stored files | tar of the files volume | `tools files-archive --out <folder>/files.tar`: every file through the provider, each SHA-256 checked against its row |
| Copy off the host | your own process | `tools backup-put --from <backup folder>`: the finished folder to the backup container or bucket, write-once, as `{folder}/{file}` |
| Restore files | untar into the volume | `tools backup-get --name <folder> --to <parent>` (checks SHA256SUMS) then `tools files-restore --from <folder>/files.tar`: unknown keys and hash mismatches are refused, identical objects skipped, nothing is overwritten |

`scripts/ops/backup` and `scripts/ops/restore` use files-archive and files-restore automatically when `WW_Storage__Provider` is not `Local`. Turn on the storage service's own protection as well (Azure: blob soft delete and versioning; AWS: bucket versioning), and keep the backup container or bucket in a different account or with a deny-delete policy where you can.

## 5. Switching provider and moving existing files
1. Take a backup (section 4) on the current provider; it contains `files.tar`.
2. Stop the API and Worker. Set the new provider's settings.
3. Run `tools files-restore --from <backup folder>/files.tar` against the new provider (keys and hashes are checked; nothing is overwritten).
4. Start the API, open /about (it names the provider) and open a few stored files; run `tools audit-verify`.
Keep the old volume or container until you are satisfied.

## 6. What was proven and what was not
Proven here (Run 18 R2, no cloud account): both providers through the real SDKs against in-process fake Blob and S3 endpoints (create-only writes, reads, deletes, backups write-once, listing, cross-organization refusal, hash checks, the about line, no secret in logs). **Live-proof owed:** a real storage account and bucket, managed identity and task role access, network rules and private endpoints, throughput of large files (docs/install/kit-verification.md).
