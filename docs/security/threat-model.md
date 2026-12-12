# Threat model summary

A summary of the main threats to a Wrenchwell installation, the control in this build, and where the evidence is.
Paths are relative to the repository root. "Not implemented in S1" means the control is designed but not in this
build's code; "licensee" means the control sits in the licensee's infrastructure.

| Asset | Threat | Control | Evidence |
|---|---|---|---|
| Tenant records | **Cross-tenant read** (one organization sees another's data) | `org_id` on every tenant table; forced row-level security keyed by `app.org_id`; fail closed with no context; tenant guard before SQL; EF query filter; 404 identical for other-organization and absent ids | `backend/src/Wrenchwell.Data/Migrations/Sql/*.generated.sql`, `backend/src/Wrenchwell.Data/Interceptors.cs`, `backend/tests/Wrenchwell.Tests.Integration/Isolation/RowLevelSecurityTests.cs`, `CatalogGuardTests.cs`; [tenancy-and-isolation.md](tenancy-and-isolation.md) |
| Tenant records | **Cross-tenant write** (insert for, move to, or change another organization's row) | RLS `WITH CHECK`; immutable `id` and `org_id` (WW003) | `M001_Foundations.sql` (`tg_immutable_keys`); NC-5 in `RowLevelSecurityTests.cs` |
| Audit trail | **Audit tamper** by the application or a compromised application account | `ww_app` has SELECT and INSERT only; UPDATE/DELETE/TRUNCATE triggers (WW001); owner guard; per-organization SHA-256 hash chain over RFC 8785 JSON; daily seals; nightly verify | `M005_Audit.*.sql`, `M013_AuditOwnerGuard.sql`, `backend/src/Wrenchwell.Modules.Audit/`, `backend/tests/Wrenchwell.Tests.Integration/Audit/AuditChainTests.cs`; [audit-chain.md](audit-chain.md) |
| Audit trail | **Audit tamper by a database superuser** | Detected (not prevented) by verification, for example a sequence gap (D41). Anchors outside the database (seal heads in backup/export manifests, seal digest email) are not implemented in S1 | `backend/src/Wrenchwell.Modules.Audit/AuditServices.cs` (`VerifyAsync`); licensee restricts superuser access |
| Retained records | **Retention bypass** (deleting a record before its period ends or while held) | No user delete inside retention; database delete guard requires an approved purge policy in context, an expired "eligible, kept" stamp and no active legal hold (WW002); users and assets never deleted; no invented periods (D32); two-person purge approval and hold release (D33, D34, D46) | `M001_Foundations.sql` (`rules.tg_guard_retention_delete`), `backend/src/Wrenchwell.Modules.Retention/RetentionService.cs`, `backend/tests/Wrenchwell.Tests.Integration/Records/RetentionTests.cs`; [retention-and-legal-hold.md](retention-and-legal-hold.md) |
| Permits, inspection records, signatures | **Regulated record tamper** (alter, back-date, delete, leave unsigned) | **Not built in S1**: permits, work orders, inspections and signatures are later slices. The audit trail and retention controls above will apply to them | n/a in S1 |
| User accounts | **Credential stuffing / password guessing** | PBKDF2 password hashing; same generic answer and timing for unknown and wrong; per-account lockout with growing duration and admin notification; MFA (TOTP) when the security rule requires it; common-password list. request rate limits per organization, per client and per anonymous address (R6d, PLT-49), plus a stricter per-address `credentials` policy on sign-in, second factor, reset, invitation and operator sign-in routes whose 429 never says which limit was hit (Run 2 C-14, D6); password reset limited to one email per account per cooldown (R6f, D84) | `backend/src/Wrenchwell.Modules.Identity/SignInService.cs`, `backend/src/Wrenchwell.Api/Infrastructure/RequestLimits.cs`, `backend/tests/Wrenchwell.Tests.Integration/Api/IdentityApiTests.cs`, `backend/tests/Wrenchwell.Tests.Integration/Run2/CredentialRateLimitTests.cs`; [authentication-and-mfa.md](authentication-and-mfa.md) |
| User sessions | **CSRF** (a hostile site makes the browser act) | Double-submit `XSRF-TOKEN` cookie and `X-XSRF-TOKEN` header with fixed-time compare, Origin check, SameSite cookies (D20) | `backend/src/Wrenchwell.Api/Infrastructure/Pipeline.cs` (`CsrfMiddleware`); `CSRF_...Then403` in `IdentityApiTests.cs` |
| User sessions | **Session theft** | Server-side sessions; only SHA-256 of the token stored; HttpOnly cookie, `__Host-` prefix and Secure when `WW_Web__SecureCookies=true`; idle and absolute expiry; revocation; session ends on deactivation | `MfaAndSessions.cs` (`SessionService`), `Pipeline.cs`; licensee must enable TLS and SecureCookies |
| The installation's network | **Egress via a dependency** (a library phones home or leaks data) | No outbound HTTP client except the configured OIDC provider (SAML and passkeys make no server-side call; Run 2 structural test `Run2RoundDTests`); structural scan of source and web build for external URLs, telemetry and licence checks; in-process no-egress test; dependency scan each release; packaged-stack proof pending R6 (D74) | `backend/tests/Wrenchwell.Tests.Structural/NoEgressAndNoLicenceTests.cs`, `backend/tests/Wrenchwell.Tests.Integration/Operations/NoEgressTests.cs`; [egress.md](egress.md), [vulnerability-management.md](vulnerability-management.md) |
| Servers and other users | **Upload abuse** (dangerous file types, oversized files, files rendered as pages) | Allowed content types and maximum size are rule data (PDF, PNG, JPEG, CSV, TXT at S1; D65); the file extension must match the declared type; file names cleaned; keys confined to the file volume; downloads sent as attachments with `nosniff` and a sandboxing content security policy. Content inspection is implemented: the first bytes must match the declared type (PDF, PNG, JPEG signatures; UTF-8 text without NUL bytes or markup) and executables (MZ, ELF, #!) are refused (`FileService.ContentProblem`). Malware scanning is **not implemented in S1** (licensee may scan the file volume) | `backend/src/Wrenchwell.Modules.Files/FileService.cs`, `backend/src/Wrenchwell.Api/Endpoints/AssetRecordEndpoints.cs` |
| Asset records | **QR scan to another organization** (a label from organization B scanned in A) | Short code resolved only within the signed-in organization; other organization or site-scope miss answers 404 with no disclosure (D60, D69) | `backend/tests/Wrenchwell.Tests.Integration/Labels/LabelPrintTests.cs` (`AST04_S6_...`), `LabelIsolationTests.cs` |
| Operator and Driver accounts | **Badge brute force** (guessing a PIN or a badge code) | Random badge code, only SHA-256 stored; PIN hashed, weak PINs refused; per-badge lockout and per-device failure limit; same answer for unknown, revoked and other-organization badges; badge only for the Operator and Driver role; session ends if roles widen (D61, D69); password sign-in by an operator requires MFA (D70) | `backend/src/Wrenchwell.Modules.Identity/BadgeService.cs`, `backend/tests/Wrenchwell.Tests.Integration/Identity/BadgeSignInTests.cs` |
| Tenant records | **Operator console overreach** (platform operators reading tenant data) | Separate realm, cookie and scheme; `ww_operator` role has USAGE on `platform` schema only; structural tests forbid the tenant data context in operator code; operator-triggered tenant effects return only counts and references and are audited (PLT-43, D46) | `backend/src/Wrenchwell.Api/Infrastructure/OperatorAuth.cs`, `M001_Foundations.sql`, `backend/tests/Wrenchwell.Tests.Structural/OperatorBoundaryTests.cs`, `backend/tests/Wrenchwell.Tests.Integration/Operator/OperatorRealmTests.cs`; [authorization.md](authorization.md) |
| Database, files, keys | **Backup theft** | **Licensee**: the application does not encrypt the database, the file volume or backups; volume and backup encryption and access control are the licensee's. Stored secrets (TOTP, SMTP, OIDC) are encrypted with Data Protection. From Run 2 (C-15, D7) the key ring is encrypted at rest with a licensee certificate when `WW_DataProtection__CertificateFile` is set; unset, every start warns and the key directory must be kept apart from database backups. The certificate is never in a backup | `backend/src/Wrenchwell.Hosting/WrenchwellServices.cs`, `backend/src/Wrenchwell.Hosting/KeyRingProtection.cs`, `backend/tests/Wrenchwell.Tests.Integration/Run2/KeyRingProtectionTests.cs`; [encryption-and-secrets.md](encryption-and-secrets.md) |
| User accounts | **One-time link token leak** (invitation, password reset, operator setup token seen in proxy logs, server logs or a `Referer`) | From Run 2 (C-16, D8) the token is in the URL fragment, which the browser never sends; the page removes it from the address bar and sends it in a POST body; old path links work for one release with `Deprecation: true` and a route-template warning | `backend/src/Wrenchwell.Api/Endpoints/LinkTokenBodies.cs`, `backend/tests/Wrenchwell.Tests.Integration/Run2/LinkTokenTests.cs`; [logging-and-pii.md](logging-and-pii.md) |
| User accounts | **SAML response forgery or replay** at the Assertion Consumer Service (unsigned or foreign-signed response, replayed assertion, response for another audience or request) | Response or assertion must be signed by a stored certificate (never one carried in the message); issuer, audience, recipient, destination, InResponseTo and validity checked with a bounded skew; request id and assertion id recorded once in `app.saml_assertion_seen` (FORCE RLS); RelayState protected and time-limited; at most 1 MB and one assertion; every refusal gives the same redirect; the ACS is on the credentials rate limit; the CSRF exemption covers the form POST to the ACS only (Run 2 C-01, D1, D2) | `backend/src/Wrenchwell.Modules.Identity/Saml.cs`, `backend/tests/Wrenchwell.Tests.Integration/Run2/SamlSignInTests.cs`, `SamlAssertionSeenIsolationTests.cs`; [authentication-and-mfa.md](authentication-and-mfa.md) |
| User accounts | **Passkey misuse** (a passkey used instead of the password, a cloned authenticator, a credential registered in two organizations) | A passkey is only a second factor after the password step; user verification required; challenges bound to the person, purpose, ticket and 5 minutes; a non-increasing signature counter refuses the answer and switches the passkey off; wrong answers count toward lockout; credential ids unique across the installation (M026) (Run 2 C-02, D3) | `backend/src/Wrenchwell.Modules.Identity/Passkeys.cs`, `backend/tests/Wrenchwell.Tests.Integration/Run2/PasskeyTests.cs`, `PasskeyIsolationTests.cs` |
| Custody records | **Custody tamper or cross-site reach** (a record changed or deleted after the fact, an asset checked out twice, someone checking in or re-dating another person's item, another site's holders disclosed) | Open/returned state enforced in the database: one open record per asset (`ux_custody_open_asset`), a returned record frozen (WW001), check-out facts fixed while open (WW003), no DELETE for any role (WW002); holder and checker rule with a reason for anyone else; site scope from the record (404 outside it); one audit event per transition (Run 2 AST-30 / INV-29, D12) | `backend/src/Wrenchwell.Data/Migrations/Sql/M028_Custody.sql`, `backend/src/Wrenchwell.Modules.Assets/Custody.cs`, `backend/tests/Wrenchwell.Tests.Integration/Run2/CustodyTests.cs`, `CustodyRecordIsolationTests.cs`; [authorization.md](authorization.md) |
| Configuration and credentials | **Secret exposure** (passwords in config, logs or the repository) | Database passwords read only from files; no default database name; secrets redacted in the audit trail; no SQL text or row values in logs; `.gitignore` excludes key and env files | `backend/src/Wrenchwell.Data/DatabaseOptions.cs`, `backend/src/Wrenchwell.Modules.Audit/AuditWriter.cs`; [logging-and-pii.md](logging-and-pii.md) |

## Residual points for the licensee

- Enable TLS at the proxy and set `WW_Web__SecureCookies=true`.
- Keep the database, API and Worker ports off user networks.
- Encrypt volumes and backups; restrict the Data Protection key directory and the database superuser and owner
  credentials.
- Treat request logs that contain full URLs as sensitive until the pre-Run 2 path links have expired (from Run 2 new
  links carry the token in the fragment; see [logging-and-pii.md](logging-and-pii.md)).
- Set the key ring certificate (`WW_DataProtection__CertificateFile`, docs/runbooks/key-rotation.md) and keep it out of
  the backups.
- Choose the final public host name before people add passkeys: renaming it invalidates every passkey.
- Set the blocking severity for the release dependency scan ([vulnerability-management.md](vulnerability-management.md)).

## Gate 5 in-flight fix (R6k, D91)

Ruled by the Orchestrator at Gate 5. One shared grant ceiling (`GrantCeiling`) now covers every path that widens access
([authorization.md](authorization.md)):

- **F1 (High), privilege escalation through teams.** A team role grant and adding a member to a team that carries roles
  are held to the same ceiling as a user grant, at each grant's own scope. A site-limited user administrator can no
  longer grant Administrator on all sites to a team and add a mailbox they control. This closes the residual R6j
  recorded.
- **F2 (Medium), widening a role.** Every permission added to a role (new or edited) must be held by the editor on all
  sites; narrowing is allowed.
- **F3 (Low), named-site grants.** A grant on named sites also needs `users.administer` on those sites.
- **F7 (Low), invitation with an unknown or retired role.** Answered 422 on `roleId` before the ceiling, nothing created.

Listed only, not changed in R6k: C4 (kept for S2).

## Review fix round 2 (R6j, D90)

From the Orchestrator's security review of head 04b2a0f (three Medium findings, verifier-confirmed):

- **C1, privilege escalation through role grants.** A role can be granted (assigned, or attached at invite) only within
  the granting person's own permissions and sites; an all-sites grant needs each permission and `users.administer` on all
  sites. A refused invitation writes nothing and returns no link ([authorization.md](authorization.md)).
- **C2, single-use link disclosure through escalation.** Escalation rules for secret-carrying types (invitation,
  password reset) are refused; an escalated copy never reuses a protected body; the link placeholder is refused in a
  template subject ([encryption-and-secrets.md](encryption-and-secrets.md)).
- **C3, separation of duties through delegation.** Hold release and purge approval refuse a delegate acting on the
  creator's behalf, like rule and retention approvals ([authorization.md](authorization.md)).


## Gate 4 Compliance/Security fix loop (R6f, decision D84)

- Privilege escalation through invitations, service accounts, team membership and delegation is closed (findings 1 to 4):
  see [authorization.md](authorization.md).
- Organizations cannot override security or limit rule sets or back-date their rule versions (finding 5); rule-set and
  retention-policy approvals are two-person always (observation 7): see [authorization.md](authorization.md).
- Import batch data follows site scope (finding 6); shown-once secrets are never kept for client-operation replay or
  exported (finding 7); the import error file neutralises spreadsheet formulas (finding 8): see
  [encryption-and-secrets.md](encryption-and-secrets.md) and [tenancy-and-isolation.md](tenancy-and-isolation.md).
- Audit redaction matches whole name segments (finding 9): see [logging-and-pii.md](logging-and-pii.md).
- Password reset has a per-account cooldown (finding 10): see [authentication-and-mfa.md](authentication-and-mfa.md).
- OIDC endpoints of a hosted organization cannot reach private addresses (finding 11): see [egress.md](egress.md).

## Gate 4 review corrections (R6g, decision D87)

From the integrator's code review of the R6f head: OIDC redirects are no longer followed and the address is checked at
connect time, and IPv6 forms embedding an internal IPv4 address are refused (items 1 and 9, [egress.md](egress.md));
import run and undo follow the batch visibility rule (item 2, [tenancy-and-isolation.md](tenancy-and-isolation.md));
upload, import and notification limits are platform-only and old organization overrides of platform-only sets are
ignored (items 3 and 4, [authorization.md](authorization.md)); a fixed import error file round-trips (item 5,
[encryption-and-secrets.md](encryption-and-secrets.md)); the release scan fails closed and applies exceptions strictly
(items 6 and 7, [vulnerability-management.md](vulnerability-management.md)); audit redaction covers any secret segment
(item 8, [logging-and-pii.md](logging-and-pii.md)).

## Review fix round 1 (R6h, decision D88)

From the Orchestrator's reviews of record (head d1ee8e3): a site-limited `records.export`, `audit.view` or
`audit.export` grant no longer reaches organization-wide data - the complete export, the audit packet, exports of
organization-level records, other people's exports beyond the person's sites, the audit viewer and security events
(SR1, same-organization authorization bypass; Tier 1 candidate; [authorization.md](authorization.md)); OIDC calls never
go through a proxy, so the connect-time address check sees the provider's address (CR3, [egress.md](egress.md)); the
import error file round trip is exact also for values that already start with an apostrophe before a formula character
(CR4, [encryption-and-secrets.md](encryption-and-secrets.md)); the release scan reads advisories printed on continuation
lines and fails closed on unparsed severity lines, a missing project result or a missing assets file (CR1,
[vulnerability-management.md](vulnerability-management.md)).
