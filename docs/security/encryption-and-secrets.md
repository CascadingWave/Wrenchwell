# Encryption and secrets

This file states only what the code does. Where the product relies on the licensee's infrastructure, it says so.

## In transit

| Path | What the product does |
|---|---|
| Browser to reverse proxy | TLS terminated at the reverse proxy (Caddy) with certificates the licensee provides, or an internal CA option; no automatic certificate request by default (decision D76). Configuration is in the packaging files, not in the application code. |
| Reverse proxy to API | Plain HTTP inside the host or container network. |
| Session and CSRF cookies | Marked Secure, and the session cookie uses the `__Host-` prefix, only when `WW_Web__SecureCookies=true` (`backend/src/Wrenchwell.Api/Infrastructure/Pipeline.cs`, decision D09). **Set it in every TLS deployment**; the default is false. |
| API/Worker to PostgreSQL | The connection string sets no SSL mode (`backend/src/Wrenchwell.Data/DatabaseOptions.cs`), so the Npgsql driver default applies. The Technical Architecture states that connections use TLS when the licensee supplies a certificate. Behaviour against a TLS-enabled server was not verified for this pack. |
| Worker to SMTP | STARTTLS, implicit TLS or none, as each organization configures. Certificate chain and host name are validated; revocation checking is off by design ([egress.md](egress.md)). |
| API to OpenID Connect provider | HTTPS only; non-https addresses are refused at configuration (`backend/src/Wrenchwell.Modules.Identity/Federation.cs`). |
| SAML 2.0 identity provider (Run 2 C-01) | No server-to-provider connection: the AuthnRequest and the response travel through the user's browser (redirect and auto-submitted form to the reverse proxy, so TLS as in the first row). The metadata is pasted, never fetched (`Saml.cs`). |
| Passkeys (Run 2 C-02) | No server-side connection: the WebAuthn ceremony runs between the browser and the authenticator; the browser allows it only over HTTPS (or localhost). |

## At rest

- **Database, file volume and backups are not encrypted by the application.** PostgreSQL has no built-in transparent
  data encryption, and uploaded files are written as-is (`backend/src/Wrenchwell.Modules.Files/FileService.cs`). Disk
  or volume encryption for the database volume, the file volume, the Data Protection key directory and backups is the
  **licensee's responsibility** (Technical Architecture, at-rest encryption statement).
- **Application encryption of stored secrets** uses ASP.NET Core Data Protection:

| Secret | Code |
|---|---|
| TOTP secrets (staff) | `backend/src/Wrenchwell.Modules.Identity/MfaAndSessions.cs` |
| TOTP secrets (platform operators) | `backend/src/Wrenchwell.Modules.Platform/OperatorAuthService.cs` |
| OpenID Connect client secret | `backend/src/Wrenchwell.Modules.Identity/Federation.cs` |
| SMTP password of each organization | `backend/src/Wrenchwell.Modules.Notifications/MailSettingsService.cs` |
| Notification bodies that carry a secret (the one-time invitation and password reset links): stored encrypted, decrypted only for email delivery to the original recipient; the in-app inbox shows a notice instead (decision D44). Since R6j (D90) an escalated copy never reuses such a body (see below) | `backend/src/Wrenchwell.Modules.Notifications/Notifier.cs` (`ProtectedBody`) |
| Short-lived sign-in tickets and single sign-on state (time-limited), including the SAML RelayState (10 minutes, `Saml.cs`) and the passkey challenges (5 minutes, bound to the person and the sign-in ticket, purpose `ww.passkey.challenge.v1`, `Passkeys.cs`) | `SignInService.cs`, `Federation.cs`, `OperatorAuthService.cs`, `Saml.cs`, `Passkeys.cs` |
| SAML provider: `client_secret_enc` holds a protected placeholder (SAML has no client secret; signed AuthnRequests are not built) | `Federation.cs` |

These secrets are never returned by the API once saved.

### Single-use links stay with their recipient (R6j C2, decision D90)

Email delivery decrypts a protected body for whoever the notification row is addressed to. Before R6j an escalation rule
could be added for any notification type, and the escalated copy reused the protected body of the original, so a holder
of `notifications.administer` could add a rule for `password_reset` naming themselves and receive another person's live
reset link. Now:

- the secret-carrying types are listed in code (`NotificationTypes.CarriesSecret`: `invitation` and `password_reset`,
  the types sent with `SecretKeys`; no migration). An escalation rule for one of them is refused with 422
  (`EscalationService.AddAsync`);
- the escalation runner never reuses a protected body: a copy of a protected (or secret-carrying) notification carries
  the inbox notice and a generic subject (`EscalationService.RunAsync`), so a rule stored before the fix forwards
  nothing secret;
- a template override cannot place the link placeholder (`{{link}}`, `NotificationTypes.SecretPlaceholders`) in the
  subject, which is stored and shown unprotected (`TemplateSafety.Check`; save and preview both refuse with 422).

Tests `R6j_C2_*` in `backend/tests/Wrenchwell.Tests.Integration/Notifications/R6jEscalationSecretTests.cs`.

## Data Protection keys

- Configured in `backend/src/Wrenchwell.Hosting/WrenchwellServices.cs`: application name `wrenchwell`, keys persisted
  to the directory in `WW_DataProtection__KeyPath`. Start-up fails, naming the setting, if it is missing.
- Encryption at rest (Run 2 C-15, decision D7): when `WW_DataProtection__CertificateFile` and
  `WW_DataProtection__CertificatePasswordFile` name a PFX and its password file (in containers: `dp_keys.pfx` and
  `dp_keys.pw` under `WW_SECRETS_DIR`, mounted by `deploy/compose.key-protection.yaml`), every key is written with its
  master key encrypted to that certificate (`ProtectKeysWithCertificate`, in `KeyRingProtection.Apply`,
  `backend/src/Wrenchwell.Hosting/KeyRingProtection.cs`). A configured certificate that cannot be opened stops start-up
  with the setting named (never the password). Unset, the keys are stored as before, readable by anyone who can read the
  directory; every start logs a warning, preflight reports `WARN key ring not encrypted` and the About page says
  "Key ring not encrypted". Keys written before the certificate was configured are re-protected in place by
  `Wrenchwell.Tools dp-keys-rotate --backup-dir <folder outside the key folder>` (docs/runbooks/key-rotation.md).
  Tests: `C15_*` in `backend/tests/Wrenchwell.Tests.Integration/Run2/KeyRingProtectionTests.cs`.
- Without a certificate, anyone holding the key directory and a database copy can decrypt the secrets listed above:
  restrict the directory to the service account and back it up separately from the database. With a certificate, the
  certificate is backed up separately from the backups (keys.tar never holds it) and is restored first.
- The API and the Worker must share the same key directory (the Worker decrypts notification bodies and SMTP passwords).
- Losing the key directory makes stored TOTP secrets, SMTP passwords and the OIDC client secret unreadable; users
  would need MFA re-enrolment and administrators would need to re-enter those settings.
  Passkeys do not depend on the key directory (only their public keys are stored, in `app.passkey`, not encrypted:
  a public key is not a secret); they depend on the relying party id, the public host name
  ([authentication-and-mfa.md](authentication-and-mfa.md)). The SAML identity provider's signing certificates are
  public certificates, stored as PEM in `app.identity_provider.saml_idp_certificates`, not encrypted.

## Hashing (one-way)

| Value | Method | Code |
|---|---|---|
| Passwords | PBKDF2 via Microsoft.Extensions.Identity.Core `PasswordHasher` (decision D07) | `SignInService.cs` |
| Badge PINs, MFA recovery codes | Same `PasswordHasher` | `BadgeService.cs`, `SignInService.cs` |
| Session tokens, invitation tokens, other one-time tokens | Random (32 bytes by default from a cryptographic generator); only SHA-256 stored | `backend/src/Wrenchwell.Modules.Identity/Crypto.cs` (`Tokens`), `UserAndRoleServices.cs` |
| Badge codes | Random; only SHA-256 stored (decision D69) | `BadgeService.cs` |
| Uploaded files | SHA-256 recorded for integrity (not secrecy) | `FileService.cs` |

## Database credentials and settings

- **Passwords come only from files.** Database passwords are read from files named by `WW_Db__AppPasswordFile`,
  `WW_Db__OperatorPasswordFile`, `WW_Db__OwnerPasswordFile` (and the bootstrap superuser file for Tools). They never
  appear in configuration values, logs or URLs; an error about a missing file does not print its path
  (`DatabaseOptions.cs`, decision D03). Development role passwords are generated into a scratch folder outside the
  repository.
- **No default database name.** `WW_Db__Name` is required; start-up stops with the setting named if it is missing
  (decision D04).
- Npgsql is configured with `IncludeErrorDetail = false`, so database error details (row values) are not attached to
  exceptions.

## No secrets in the repository

- `.gitignore` excludes `.env`, `.env.*` (except `.env.example`), `*.pem` and `*.key`.
- The Compliance/Security Engineer's checklist includes a secrets-in-code scan
  (`docs/podium/roles/compliance-security-engineer.md`). A separate automated secrets scanner is not part of the S1
  build.

## Shown-once secrets and client-operation replay (R6f finding 7, decision D84)

Routes whose answer holds a secret shown once (API key creation, badge issue, invitation, authenticator enrolment and
recovery codes) carry the `.ReturnsSecret()` endpoint marker. The client-operation middleware stores only the status of
such a call, never its body, and answers a replay of the same operation id with 409 instead of the secret; the first
call still prevents a second execution. `app.idempotency_key.response_body` is redacted in every export
(`ClientOperations.cs`, `ExportService.IsSecretColumn`; tests `R6f_F7_*`).

## Import error file (R6f finding 8, decision D84)

The downloadable error file neutralises spreadsheet formulas: a cell that starts with `=`, `+`, `-`, `@`, tab or carriage
return is written with a leading single quote, so it shows as text (a value such as `-5` shows as `'-5`). The importer
always reads the original values (`Csv.Neutralise`, `ImportService.ErrorFile`; test `R6f_F8_*`). Correction of R6g item 5
(decision D87): when the fixed error file is uploaded again (its header carries the `row_number` or `error` column), the
importer removes exactly that quote (a leading `'` followed by `=`, `+`, `-`, `@`, tab or carriage return), so the stored
values equal the originals; any other file is read as written (`Csv.ParseForImport`; tests `R6g_5_*`).
Correction of R6h CR4 (decision D88): a value that already starts with one or more quotes followed by one of those
characters (`'=A1`, `''-5`) is written with one more quote, and the importer removes exactly one quote from any value
of that shape, so neutralise-then-restore gives every value back (before, `'=A1` came back as `=A1`; tests `R6h_CR4_*`).
