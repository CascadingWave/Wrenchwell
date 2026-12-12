# Installing and running Wrenchwell (installed edition)

**For:** the licensee's IT administrator. **Requirement:** PLT-01 (with PLT-02 upgrade, PLT-03 backup and restore,
PLT-04 no outbound calls, PLT-46 per-organization export and import). You do not need to read source code. Every
command below is run from the folder where the release package was unpacked (it contains `deploy/`, `scripts/ops/`
and `docs/`). Each script prints all its parameters with `--help`.

The hosted edition (operated by CascadingWave) runs the same package; the differences are noted where they matter.

## Other ways to install (Run 18)

This page installs the compose set on your own host. For the clouds and the related guides:

| Guide | What it covers |
|---|---|
| [azure.md](azure.md) | Wrenchwell on Azure (Container Apps, PostgreSQL flexible server, Key Vault, blob, Front Door) with deploy/azure |
| [aws.md](aws.md) | Wrenchwell on AWS (ECS Fargate, RDS, Secrets Manager, S3, EFS, ALB) with deploy/aws |
| [database-bootstrap.md](database-bootstrap.md) | the database roles on managed PostgreSQL without a superuser (bootstrap-managed, bootstrap-verify) |
| [storage.md](storage.md) | stored files and backups on the local volume, Azure Blob or S3 |
| [scaling.md](scaling.md) | vertical and horizontal scaling, what each API copy holds |
| [managed-postgres-versions.md](managed-postgres-versions.md) | PostgreSQL 18.6 on the managed services (documentation read on 2026-12-08) |
| [kit-verification.md](kit-verification.md) | how the kits were checked and what a live deployment still owes |
| [mobile-build-guide.md](mobile-build-guide.md) | building the technician app for your own server |

## 1. What you are installing

| Part | Container | Listens | Reachable by users |
|---|---|---|---|
| Reverse proxy and web app (Caddy, Apache-2.0) | `web` | 8443 (HTTPS) and 8080 (HTTP) inside; published as `WW_HTTPS_PORT` (443) and `WW_HTTP_PORT` (80) | yes, the only published ports |
| API (.NET 10) | `api` | 5400, internal network only | no (through the proxy at `/api`) |
| Background worker | `worker` | 5401 (`/healthz` only), internal | no |
| PostgreSQL 18 | `postgres` | 5432, internal | no |
| Maintenance commands (Wrenchwell.Tools) | `tools` (runs on demand, never started by `up`) | none | no |

Data lives in three places, which every backup covers: the database (volume `pgdata`), the stored files (volume
`files`) and the Data Protection keys (volume `dpkeys`, needed to read encrypted values and existing sign-in cookies).

The product makes no outbound connection except to the mail server and sign-in provider an organization
administrator configures (docs/security/egress.md). There is no licence check, no update check and no telemetry.
OpenID Connect sign-in needs direct outbound HTTPS from the API to the identity provider: these calls never go
through a proxy (`HTTPS_PROXY`/`HTTP_PROXY` are ignored for them, decision D88), so allow the provider in the firewall.

## 2. Requirements

- Linux x86-64 host (Docker Desktop on Windows or macOS is for evaluation only), 4 GB memory or more, 10 GB free
  disk for the images, the database and one full backup (more for your backup history).
- Docker Engine 24 or later with the compose plugin 2.20 or later.
- The release package: `wrenchwell-images-<version>.tar` (the four images; nothing is downloaded from the internet),
  `deploy/compose.yaml`, `deploy/env.example`, `deploy/Caddyfile`, `scripts/ops/`, `docs/`.
- A host name for the installation (for example `cmms.example.com`) in your DNS, and a TLS certificate for it from
  your certificate authority, as PEM files (certificate chain with the leaf first, and the unencrypted private key).
  Without one you can use Caddy's internal certificate authority (section 5), but every browser must then be told to
  trust its root.
- A time source: the host clock must be synchronised (chrony or systemd-timesyncd against your own time server).
  Signed records, sessions and the audit trail depend on it.
- For mail: your own SMTP server (configured later in the application, per organization).

## 3. Load the images

```sh
docker load -i wrenchwell-images-<version>.tar
docker image ls | grep -E 'wrenchwell|postgres'
```

## 4. Secrets

Create a folder for the four database passwords, readable only by root, and one file per password: one line of at
least 16 letters or digits each (for example `tr -dc A-Za-z0-9 < /dev/urandom | head -c 32`). The files need mode
0444 so the containers' non-root users can read their read-only mounts; the folder's 0700 keeps them private.

```sh
sudo install -d -m 0700 /etc/wrenchwell/secrets
for f in pg_superuser ww_owner ww_app ww_operator; do
  sudo sh -c "tr -dc A-Za-z0-9 < /dev/urandom | head -c 32 > /etc/wrenchwell/secrets/$f.pw"
done
sudo chmod 0444 /etc/wrenchwell/secrets/*.pw
```

Who holds which: `pg_superuser` and `ww_owner` only the `tools` service (bootstrap, migrate, import); `ww_app` the
API and the Worker; `ww_operator` the API (operator console and register) and `tools`. Keep a copy of these files in
your password vault: a restore on a new host needs the same `ww_*` passwords or a fresh `tools bootstrap` with new
ones.

## 5. Certificates

Choose one, and set `WW_TLS_MODE` accordingly:

- **files** (recommended): put the certificate chain and the key into a folder, for example
  `/etc/wrenchwell/tls/fullchain.pem` and `/etc/wrenchwell/tls/privkey.pem`, folder mode 0700, files 0444. Set
  `WW_TLS_DIR`, `WW_TLS_CERT_FILE`, `WW_TLS_KEY_FILE`. Renewal: replace the two files and run
  `docker compose ... restart web`. Preflight checks expiry (warns 30 days ahead), host name and key match.
- **internal**: Caddy issues a certificate for `WW_PUBLIC_HOSTNAME` from its own local authority. Nothing is
  requested from the internet. Distribute the root certificate to your users' devices: after the first start it is in
  the `caddy_data` volume at `caddy/pki/authorities/local/root.crt`
  (`docker compose ... cp web:/data/caddy/pki/authorities/local/root.crt .`). `WW_TLS_DIR` must still exist (it may
  be empty).

The proxy never contacts a certificate authority: no ACME, no OCSP stapling (deploy/Caddyfile). HTTP on port 80 only
answers `/healthz` and redirects everything else to HTTPS. Camera scanning in phone browsers needs HTTPS.

## 6. The env file

```sh
sudo install -d -m 0750 /etc/wrenchwell
sudo cp deploy/env.example /etc/wrenchwell/wrenchwell.env
sudo chmod 0640 /etc/wrenchwell/wrenchwell.env
sudoedit /etc/wrenchwell/wrenchwell.env
```

Every line is explained in the file. The ones you must fill or check:

| Setting | Value |
|---|---|
| `WW_VERSION` | the release tag of the images you loaded |
| `WW_Db__Name` | your database name, for example `wrenchwell_prod`. **Empty in the example on purpose: there is no default database name** (decision D04); every script also takes `--database` and refuses to run without it |
| `WW_SECRETS_DIR` | the folder of section 4 |
| `WW_PUBLIC_HOSTNAME`, `WW_PUBLIC_URL` | `cmms.example.com` and `https://cmms.example.com` (add `:port` to the URL when `WW_HTTPS_PORT` is not 443). **Company sign-in (OIDC):** `WW_PUBLIC_URL` becomes `Notifications:PublicBaseUrl`, and from Run 17 (S17-4) the OIDC `redirect_uri` is built from it. It must be exactly the origin that serves `/api/v1/auth/sso` (scheme, host and port as users reach it), and the callback registered at the identity provider must be that origin plus the callback path. If they differ, every company sign-in fails at the provider. |
| `WW_TLS_MODE`, `WW_TLS_DIR`, `WW_TLS_CERT_FILE`, `WW_TLS_KEY_FILE` | section 5 |
| `WW_BACKEND_SUBNET`, `WW_Web__TrustedProxies` | a free private range and the proxy's address in it (defaults `172.30.80.0/24`, `172.30.80.10`). The API trusts the client address in `X-Forwarded-For` only from that address (address allow-lists, PLT-19) |
| `WW_Web__SecureCookies` | `true` (required behind TLS; preflight refuses anything else) |
| `WW_Identity__DefaultOrganization` | the organization code you give in section 9, for a single-organization installation |
| `WW_Operator__Enabled` | `false` for an installed single-licensee deployment (the operator console routes are not mapped); `true` for the hosted edition |
| `WW_BACKUP_DIR` | host folder for backups and exports, owned by the containers' user: `sudo install -d -o 1654 -g 1654 -m 0750 /var/backups/wrenchwell` |

## 7. Preflight

```sh
sudo scripts/ops/preflight.sh --database wrenchwell_prod --env-file /etc/wrenchwell/wrenchwell.env --log /var/log/wrenchwell/preflight.log
```

It checks the container runtime, every setting (missing, empty or misspelt), the secret files (without showing
them), the certificate (expiry, host name, key match), free ports, disk, memory, the clock (synchronised, and the
Docker engine and database clocks within 60 seconds of the host), the loaded images and the compose file. Each
`FAIL` line names the problem and the fix. **Do not start anything until it prints `PREFLIGHT PASSED`** (exit code 0).
Options: `--installed` (before an upgrade, when the installation already runs), `--min-disk-gb`, `--min-memory-gb`,
`--clock-tolerance`.

## 8. First start

Set two shell variables to keep the commands short:

```sh
ENV=/etc/wrenchwell/wrenchwell.env
DC="docker compose -f deploy/compose.yaml --env-file $ENV"
```

1. Start the database and create the roles and the database (superuser; idempotent):
   `$DC up -d postgres` then `$DC run --rm tools bootstrap --create-database`
2. Create the schema, audit partitions and the system data: `$DC run --rm tools migrate`
3. Start the application: `$DC up -d`. Compose starts the API first, waits until its health check passes, then the
   Worker and the proxy.
4. Check health (section 10).

## 9. First administrator (once)

```sh
sudo scripts/ops/bootstrap-admin.sh --database wrenchwell_prod --env-file $ENV --log /var/log/wrenchwell/bootstrap-admin.log \
  --org acme --org-name "Acme Facilities" --time-zone America/Chicago --email it.admin@acme.example \
  --name "IT Administrator" --link-file /var/backups/wrenchwell/first-admin.link
```

This creates the first organization and invites its first administrator. The one-time sign-up path is written to
the link file (never shown in the terminal or the log). Open `https://<WW_PUBLIC_HOSTNAME><path from the file>` in a
browser, set the password, enrol the second factor, then delete the file. The link expires after the time printed.
The command refuses to run again once the installation has an organization: further administrators are invited in
the application (Users). A locked-out administrator is unlocked with
`$DC run --rm tools break-glass-unlock --org <code> --email <e> --reason "<why>"` (audited).

## 10. Health checks

- `$DC ps`: `postgres`, `api`, `worker`, `web` show `healthy`. The checks call `GET /healthz` on the API (5400) and the
  Worker (5401), and the proxy's own `/healthz`; the API and Worker report unhealthy (503) when the database does
  not answer.
- From a workstation: `curl -f https://cmms.example.com/healthz` answers `{"status":"healthy"}`.
- Logs: `$DC logs api worker web` (JSON lines on stdout, kept by Docker with rotation at 20 MB x 5). Logs never contain
  passwords, tokens or personal data; the proxy writes no per-request access log because invitation and reset links
  carry one-time tokens in their paths.
- In the application: the About screen shows the version and mode; administrators of an organization see Audit
  trail, Seals and verification.

## 11. Backups

```sh
sudo scripts/ops/backup.sh --database wrenchwell_prod --out /var/backups/wrenchwell --env-file $ENV --log /var/log/wrenchwell/backup.log
```

One dated folder with `database.dump` (pg_dump custom format), `files.tar`, `keys.tar`, `rowcounts.tsv`,
`migrations.txt`, `config-inventory.txt` (setting names, no secrets), `missing-files.txt`, `manifest.json` and
`SHA256SUMS`. The backup is recorded in the operations register. Schedule it at least daily (cron or a systemd
timer), copy the folder to storage you control, **encrypt it** (it holds every organization's data and the keys) and
keep it as long as your retention policy says. Records purged in the application remain in older backups until those
backups age out.

## 12. Restore test (do it now, and before every upgrade cycle)

A backup that was never restored is not a backup. Restore into a database with an obvious test name, on the same or
another host with the same release:

```sh
sudo scripts/ops/restore.sh --database wrenchwell_restore_test --from /var/backups/wrenchwell/wrenchwell-backup-wrenchwell_prod-<time> \
  --env-file /etc/wrenchwell/restore-test.env --log /var/log/wrenchwell/restore-test.log            # dry run first
sudo scripts/ops/restore.sh ... --execute --test                                                    # then for real
```

Use an env file whose `WW_Db__Name` is the test name and whose compose project (`WW_PROJECT_NAME`), ports and
`WW_BACKEND_SUBNET`/`WW_Web__TrustedProxies` differ from production, so the restored copy has its own containers and
volumes; start its database first (`docker compose -f deploy/compose.yaml --env-file /etc/wrenchwell/restore-test.env up -d postgres`).
The script verifies every checksum first (a changed byte
stops it before anything is applied), refuses a backup from a newer release, refuses a non-empty target unless you
repeat its name with `--confirm` (then a safety copy is taken first), restores the database in one transaction,
compares the row count of every table with the backup, restores files and keys, runs `migrate`, verifies every
organization's audit chain and records the result ("restore test passed") in the operations register. Then sign in
to the restored copy and open an asset and one stored document. Details: docs/runbooks/restore.md.

## 13. Upgrade

```sh
docker load -i wrenchwell-images-<new version>.tar
sudo scripts/ops/preflight.sh --installed --database wrenchwell_prod --env-file $ENV --log /var/log/wrenchwell/preflight.log
sudo scripts/ops/upgrade.sh --database wrenchwell_prod --version <new version> --backup-dir /var/backups/wrenchwell \
  --env-file $ENV --log /var/log/wrenchwell/upgrade.log              # dry run: checks and prints the plan
sudo scripts/ops/upgrade.sh ... --execute
```

The script takes a pre-upgrade backup (and refuses to continue without one), stops the services, switches
`WW_VERSION` in the env file (keeping a copy), runs `migrate`, starts the services, waits for health and verifies the
audit chains. If anything fails it rolls back by itself: previous version, pre-upgrade backup restored, health
checked; the operations register shows the upgrade as succeeded, refused or rolled back. Keep users out until it
reports `UPGRADED`. Details and the manual rollback: docs/runbooks/upgrade.md.

## 14. One organization: export and import

- Export (for an organization that leaves or moves): `scripts/ops/tenant-export.sh --database wrenchwell_prod --org acme --out /var/backups/wrenchwell/acme-export --env-file $ENV --log ...`
- Import into another installation that does not have that organization: `scripts/ops/tenant-import.sh --database <target> --org acme --from <export folder> --env-file <target env> --log ... [--admin-email <e> --admin-password-file <f>] --execute`

Passwords, second factors and tokens never leave an installation in an export; after an import users reset their
password (or one administrator gets a password from a file with `--admin-email`) and enrol their second factor again.
Each person's own interface settings (menu groups, favorites, recent items, view options, saved filters; table
`app.person_preference`) are not tenant records and are left out of the export by name; after an import people start
with the default settings.
Details: docs/runbooks/tenant-offboarding.md.

## 15. Uninstall

1. Take a final backup (section 11) and an export of each organization if they asked for one; verify both.
2. `$DC down` stops and removes the containers and networks; the volumes (database, files, keys) stay.
3. Only when the records' retention obligations allow it and the organizations have confirmed in writing: remove the
   volumes (`$DC down --volumes`), the backups under `WW_BACKUP_DIR`, the env file and the secrets folder, and
   `docker image rm` the Wrenchwell images. Removing the volumes destroys every record; there is no undo.

## Passkeys and the public host name (Run 2 C-02)
Passkeys are bound to the installation's host name (the host of `WW_PUBLIC_URL`, that is `WW_PUBLIC_HOSTNAME`: the
WebAuthn relying party id). Changing the
host name later makes every registered passkey unusable: people sign in with their authenticator app or a recovery
code (or an administrator resets their second factor) and add their passkeys again. Choose the final host name before
people add passkeys. WebAuthn needs HTTPS (or localhost) and a domain name, not an IP address.

## Settings added in Run 2

| Setting | What it does | Default | In the compose set |
|---|---|---|---|
| `WW_DataProtection__CertificateFile`, `WW_DataProtection__CertificatePasswordFile` | encrypt the Data Protection key ring with a licensee certificate (C-15); set but unusable stops start-up | unset (keys unencrypted, warning at every start) | set by `deploy/compose.key-protection.yaml` from `WW_SECRETS_DIR/dp_keys.pfx` and `dp_keys.pw` ([key-rotation runbook](../runbooks/key-rotation.md)) |
| `WW_Web__AuthRequestsPerWindow`, `WW_Web__AuthWindowSeconds` | per-address limit on the credential routes (C-14), on top of the general limits | 20 per 60 seconds | listed in `deploy/env.example`, but **not passed to the api container** by `deploy/compose.yaml` (nor are `WW_Web__AnonymousRequestsPerWindow` and `WW_Web__AnonymousWindowSeconds`), so the defaults apply; host mode reads them from the environment |
| `WW_Fido2__ServerDomain`, `WW_Fido2__Origins` | override the passkey relying party id and the allowed origins (comma list) (C-02) | the host and the origin of the public address | not passed by `deploy/compose.yaml`; the public address applies |
| `WW_Notifications__PublicBaseUrl` (existing) | the public address; from Run 2 also the SAML SP entityID base (`{address}/saml/<org code>`), the ACS address and the passkey relying party id | unset: SAML uses the request's own address, passkeys fall back to `localhost` | set from `WW_PUBLIC_URL` (required) |

SAML single sign-on (C-01) needs no installation setting: an organization administrator configures it on the
**Single sign-on providers** page (`/admin/sso`) by pasting the identity provider's metadata, and gives the provider
the SP metadata from `/api/v1/auth/sso/saml/metadata?org=<code>`. The installation makes no call to the provider.

## Mobile app: reachability, push and HTTPS (Run 8)

How phones reach the server on mobile data, why a release build accepts only an https:// server address, how address
ranges refuse phones on mobile data, and the push rules (off until a second administrator approves; the hosted relay is a
recorded exception; the payload carries no detail): [mobile-reachability.md](mobile-reachability.md).

Building the app for a licensee (EAS build profiles, the iOS cloud build, Android, the build-time settings such as
the server address, and the manual checks owed on real phones): [mobile-build.md](mobile-build.md). Nothing in the
repository submits the app to a store.

## Troubleshooting

| Symptom | Check |
|---|---|
| `api` never becomes healthy | `$DC logs api`: a missing setting is named at start ("cannot start; missing or invalid settings: ..."); the database must exist (section 8 step 1) and be migrated (step 2) |
| Browser warns about the certificate | `WW_TLS_MODE=internal` without the root distributed, or the certificate does not cover `WW_PUBLIC_HOSTNAME` (preflight says which) |
| Sign-in works but every change says "The request could not be verified" | the browser's address differs from `WW_PUBLIC_URL`, or a second proxy in front rewrites the Host header |
| Address allow-lists block everyone | `WW_Web__TrustedProxies` does not equal the proxy's address; break-glass with `--clear-ip-allow` |
| A script says the database name is required | every script needs `--database`; there is no default |
