# Overview - components, data flows, ports, supported environments

## Components

| Component | What it is | Source |
|---|---|---|
| Reverse proxy | Caddy (Apache-2.0). Terminates TLS with certificates the licensee provides (or an internal CA option), serves the web app's static files and forwards `/api` to the API. No automatic certificate (ACME) request and no OCSP stapling, so it makes no outbound call (decision D76). | `deploy/Caddyfile`, `docker/web.Dockerfile`, `deploy/compose.yaml` |
| Web app | Angular single-page application, served as static files. No CDN fonts, scripts or icons. | `frontend/`; see [egress.md](egress.md) |
| API host | ASP.NET Core (.NET 10) on Kestrel. All business logic, sign-in, the operator console API. | `backend/src/Wrenchwell.Api/Program.cs` |
| Worker host | ASP.NET Core host that runs background work per organization: notification delivery, the nightly records job (audit seal and verify, retention eligibility), queued exports, and from Run 2 the custody overdue job every cycle and, once at each start, the baseline upgrade of existing organizations (`TenantBaselineUpgrades.cs`). Exposes only `/healthz`. | `backend/src/Wrenchwell.Worker/Program.cs`, `backend/src/Wrenchwell.Hosting/OrganizationJobs.cs` |
| Tools | Command-line host for database bootstrap, migrations, audit partitions and operator creation. Runs on demand, not as a service. | `backend/src/Wrenchwell.Tools/` |
| Database | PostgreSQL 18. Three application roles (`ww_owner`, `ww_app`, `ww_operator`); see [tenancy-and-isolation.md](tenancy-and-isolation.md). | `backend/src/Wrenchwell.Data/Migrations/Sql/` |
| File volume | Uploaded documents and generated files, one file per key under the configured root (`WW_Files__Root`). | `backend/src/Wrenchwell.Modules.Files/FileService.cs` |
| Data Protection key directory | Keys used to encrypt stored secrets (`WW_DataProtection__KeyPath`); from Run 2 encrypted at rest with a licensee certificate when `WW_DataProtection__CertificateFile` is set (C-15). | `backend/src/Wrenchwell.Hosting/WrenchwellServices.cs`, `backend/src/Wrenchwell.Hosting/KeyRingProtection.cs` |

In development only, a small Node static server (`scripts/serve-static.mjs`) stands in for the reverse proxy: it
serves the production build on 127.0.0.1 and proxies `/api` to the API. It is not a production component.

## Data flows

| # | From | To | What | Protection |
|---|---|---|---|---|
| 1 | User's browser | Reverse proxy (443) | Web app files, API calls (JSON), file uploads and downloads | TLS at the proxy with the licensee's certificate; session cookie HttpOnly, Secure when TLS is on ([authentication-and-mfa.md](authentication-and-mfa.md)) |
| 2 | Reverse proxy | API (Kestrel) | `/api/...` requests | Plain HTTP inside the host or container network |
| 3 | API, Worker, Tools | PostgreSQL | All business data, audit trail | Separate database roles; row-level security per organization; TLS only if the licensee configures it (the code sets no SSL mode, so the Npgsql driver default applies; not verified) |
| 4 | API, Worker | File volume | Uploaded documents | Organization-prefixed keys, path confinement; files are not encrypted by the application |
| 5 | Worker (and the test send in the API) | The organization's own SMTP server | Notification email (plain text) | STARTTLS, implicit TLS or none, as the organization administrator configures; see [egress.md](egress.md) |
| 6 | API | The organization's OpenID Connect provider (token endpoint and JWKS address) | Single sign-on code exchange and signing keys | HTTPS only (the configuration refuses non-https addresses) |
| 7 | User's browser | The organization's OpenID Connect provider | Sign-in redirect | Between the browser and the provider |
| 8 | User's browser | The organization's SAML 2.0 identity provider, and back to `POST /api/v1/auth/sso/saml/acs` (Run 2 C-01) | AuthnRequest (redirect) and the signed response (auto-submitted form) | Between the browser and the provider, then TLS to the proxy as in flow 1; the server makes no call to the provider |
| 9 | User's browser | The user's authenticator (security key, phone, platform authenticator) (Run 2 C-02) | WebAuthn passkey ceremony | Local to the browser; only the signed answer reaches the API (flow 1) |

There is no other outbound flow: no telemetry, update check, licence check or CDN ([egress.md](egress.md)).

## Ports

Aligned with `deploy/compose.yaml` (R6a). Only the proxy publishes ports; every other listener is on the internal
`backend` network of the compose set.

| Port | Listener | Where | Exposed to users | Notes |
|---|---|---|---|---|
| 443/tcp (`WW_HTTPS_PORT`) | Reverse proxy (Caddy), HTTPS; container port 8443 | Production | Yes | TLS terminated here with licensee certificates or the internal CA (D76); security headers and CSP set here (`deploy/Caddyfile`) |
| 80/tcp (`WW_HTTP_PORT`) | Reverse proxy (Caddy), HTTP; container port 8080 | Production | Yes | Answers `/healthz`; everything else is redirected (308) to `WW_PUBLIC_URL` |
| 5400/tcp | API (Kestrel) | Development host (`scripts/dev/stack.ps1`, `--urls http://127.0.0.1:5400`); container port in production | No (loopback in development; internal network behind the proxy in production) | `ASPNETCORE_URLS=http://+:5400` in the image |
| 5401/tcp | Worker `/healthz` | Development host (`scripts/dev/stack.ps1`); container port in production | No | Health check only |
| 4400/tcp | Development static server (`scripts/serve-static.mjs`) | Development host only, bound to 127.0.0.1 | No | Not shipped as a production listener |
| 5435/tcp | PostgreSQL | Development host (`scripts/dev/ww-env.ps1`) | No | 5432 inside a container; the product's default when no port is set is 5432 (`backend/src/Wrenchwell.Data/DatabaseOptions.cs`) |

The database, API and Worker ports should not be reachable from user networks; only the reverse proxy should be.

## Supported environments

From the Technical Architecture (`docs/architecture/Wrenchwell_Technical_Architecture_v1.html`, section 14):

- **Primary target:** Linux x86-64 with Docker Engine and Docker Compose v2.
- **Evaluation only:** Docker Desktop on Windows (its licence terms are the licensee's to check).
- **Database:** PostgreSQL 18 (`docs/podium/stack-rules.md` section 2).
- **Browsers:** the automated end-to-end suite runs on Chromium desktop plus a narrow phone-width viewport
  (`docs/podium/stack-rules.md` section 3). Other browsers are not verified in S1.

## Licensee responsibilities

- Certificates for the reverse proxy and their renewal.
- Network placement: only the proxy reachable by users; database, API and Worker ports kept internal.
- Disk or volume encryption for the database volume, the file volume, the key directory and backups
  ([encryption-and-secrets.md](encryption-and-secrets.md)).
- Host patching, container runtime updates and backups.
