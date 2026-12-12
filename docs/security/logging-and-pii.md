# Logging and personal data

## Rule

No secrets or personal data in logs, URLs or error messages (`docs/podium/stack-rules.md` section 1, prohibited list;
Technical Architecture section 16). Business events that matter for accountability go to the audit trail
([audit-chain.md](audit-chain.md)), not to logs.

## Application logs (API and Worker)

- **Where.** The API and Worker use the standard ASP.NET Core logging providers with no extra sink configured (no
  logging configuration file is shipped in `backend/src/Wrenchwell.Api` or `backend/src/Wrenchwell.Worker`); output goes
  to the console, which the container runtime or service manager collects. Nothing is sent to an external log service
  ([egress.md](egress.md)).
- **Structured.** Log calls use message templates with named values, for example
  `"Background job {JobId} failed for organization {OrgId}"`, not string concatenation.
- **What is logged.** Organization ids, job ids, batch ids, counts, request method and path, status codes and problem
  types. A search of the S1 log statements (`log.Log...` in `backend/src`) found no email address, name, token or
  password passed to a log call.
- **Database statements stay out of logs.** Entity Framework Core logging is filtered to Warning and above, so SQL text
  is not logged (`backend/src/Wrenchwell.Hosting/WrenchwellServices.cs`), and Npgsql is configured with
  `IncludeErrorDetail = false`, so row values are not attached to database errors
  (`backend/src/Wrenchwell.Data/DatabaseOptions.cs`).
- **Errors.** Unhandled errors are logged with the exception at Error level, with method and path; refused requests
  (4xx) are logged at Information with status, problem type, method and path
  (`backend/src/Wrenchwell.Api/Infrastructure/Pipeline.cs` `ProblemMiddleware`). An audit chain break is logged at
  Error with organization id and sequence (`backend/src/Wrenchwell.Hosting/OrganizationJobs.cs`).
- **Settings errors** name the missing setting, never its value; a missing password file is reported without its path
  (`DatabaseOptions.cs`).

## Log statements added in Run 2

Checked 2026-11-02 against `backend/src` (the `Log...` calls added since the Run 1 merge 1820f39, Round E included).
None passes an email address, a name, a token, a password or a SAML or WebAuthn payload:

| Message | Level | Values | Code |
|---|---|---|---|
| `Request rate limit reached for organization {OrgId} (client {Client}) on {Method} {Route}; retry after {Seconds} s` | Warning | organization id, client kind (`session`, `api key` or `address`; never the session id, key id or address itself), method, route template, seconds | `backend/src/Wrenchwell.Api/Infrastructure/RequestLimits.cs` (C-14) |
| `Deprecated link-token route used: {Method} {Route}` | Warning | method and route template, never the token | `backend/src/Wrenchwell.Api/Endpoints/LinkTokenBodies.cs` (C-16 old link routes) |
| `{KeyRingWarning}` | Warning | the fixed text "Key ring not encrypted: set ..." or the certificate expiry date; never a path to the password or the password | `backend/src/Wrenchwell.Hosting/KeyRingProtection.cs` (C-15) |
| `Baseline upgrade added {Grants} role grant(s) for organization {OrgId}` / `Baseline upgrade failed for organization {OrgId}` / `Baseline upgrade failed` | Information / Error | count, organization id, the exception | `backend/src/Wrenchwell.Hosting/TenantBaselineUpgrades.cs`, `backend/src/Wrenchwell.Worker/Program.cs` (custody, F16) |
| `Custody overdue processing failed for record {RecordId}` / `Custody overdue job failed for organization {OrgId}` | Error | record id or organization id, the exception | `backend/src/Wrenchwell.Modules.Assets/CustodyOverdue.cs`, `backend/src/Wrenchwell.Hosting/CustodyRegistration.cs` |

SAML (`Saml.cs`) and passkey (`Passkeys.cs`) code writes no log line: a refusal reason goes only to the audit event
`security.sign_in_failed`. Custody notes, reasons and conditions go to the audit trail (old and new values), not to
logs.

## Error messages returned to users

- Errors are returned as `application/problem+json` with a type, title, status, a plain-language detail and a trace
  reference (`Pipeline.cs` `Problems.WriteAsync`). An unexpected error returns a generic message and the reference,
  with no stack trace, SQL or internal detail.
- A not-found answer never names the entity and is identical for a missing id and another organization's id.

## The development static server

`scripts/serve-static.mjs` (development only) writes one line per request, `METHOD URL STATUS DURATION`, to the file
given with `--log`, or to standard output. The development launcher (`scripts/dev/stack.ps1`) passes a log file.

## Points for the licensee

- **URLs in request logs (Run 2 C-16).** Invitation, password-reset and operator setup links issued from Run 2 on carry
  the one-time token in the URL fragment (`/invitation#{org}.{token}`, `/password-reset#{org}.{token}`,
  `/operator/sign-in#setup={token}`). A browser never sends the fragment, so no server, proxy or `Referer` sees it; the
  page sends the token in a POST body (`POST /api/v1/auth/invitations/peek|accept`, `/auth/password-reset/peek|complete`,
  `/operator/auth/setup`). The API logs route templates, never paths (`RequestLogMiddleware`). Links issued before
  Run 2 still carry the token in the path (`/invitation/{org}.{token}`, `/api/v1/auth/invitations/{token}`) and keep
  working for one release with a `Deprecation: true` header; until they expire, a component that logs full request URLs
  (a reverse proxy access log if enabled, the development static server) could record one. Tokens are single-use and
  expire (`invitation.ttl_hours`, reset TTL).
- **Source addresses** of users are recorded in the audit trail (they can be personal data); they are not written to
  application logs by the code reviewed.
- Log retention and rotation for container output are set by the licensee's container runtime.

## Audit redaction by name segment (R6f finding 9, decision D84)

Audit old and new values are redacted by whole name segments (snake_case or camelCase), never substrings, so business
values such as `assets_keeping_class` are kept. Corrected by R6g item 8 (decision D87; the R6f rule looked only at the
last segment and let `secret_key`, `token_value` or `access_token_plain` through): a member is redacted when ANY segment
is a secret word (password, passwd, passphrase, secret, token, pin, verifier, otp, totp, credential, credentials), or when
a key, hash, encrypted or code segment has a secret context in another segment (key, recovery, private, signing, api,
access, secret, password, token, pin: `key_hash`, `api_key`, `private_key`, `recovery_code_hashes`); unless the last
segment marks metadata about the secret (at, on, date, time, length, count, days, minutes, hours, seconds, depth, required,
enabled, changed, policy, ttl, expires, expiry, history, and endpoint so an identity provider's `token_endpoint` address
stays readable), so `password_set_at` and `token_expires_at` are kept (`AuditWriter.IsSecretName`; tests `R6f_F9_*`,
`PLT22_AC6_*` and `R6g_8_*`).
