---
id: PLT-21
title: "Encryption and secrets handling"
module: PLT
priority: Must
phase: 1a
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["A14", "A18"]
owner-overlap: "Owner."
screens: ["scr-plt-orgsettings-detail", "scr-idn-password-reset"]
components: []
---

# PLT-21 - Encryption and secrets handling

## Requirement

Verbatim from the Module H table (priority column: Must (1a); source: STK (no sensitive data in URLs or logs); SME:PN; open question: none):

> Encryption in transit and at rest; secrets kept out of code, logs and URLs; no sensitive data in query strings

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair: reset links single-use with short expiry; no secrets in mail bodies; secrets from file or environment; mail passwords encrypted per tenant [V Consult_Priya_Nair s5; arch_decisions_brief A14].
- Walter Fontaine: audit old/new values redact secrets but never redact business values [V Consult_Walter_Fontaine s8].

## Acceptance

### PLT-21-AC1: Secrets never appear

- **Given** a mail password, an API key, a reset token and a client secret entered
- **When** logs, audit values, exports, diagnostic bundle and URLs are scanned
- **Then** none contain the secret values; audit shows 'redacted'

### PLT-21-AC2: Transport encryption

- **Given** the packaged deployment
- **When** plain HTTP is requested to the web entry point
- **Then** it is redirected or refused; services use TLS to the database and mail server where the licensee configures it

### PLT-21-AC3: At-rest encryption of stored secrets

- **Given** mail settings saved
- **When** the database row is inspected
- **Then** the secret is encrypted, not plain

### PLT-21-AC4: No sensitive data in query strings (edge)

- **Given** all routes
- **When** a route scan and request log review
- **Then** no token, key or password is carried in a query string; reset and invitation tokens travel in the path and are single use

### PLT-21-AC5: Business values are not redacted

- **Given** a field change of a business value
- **When** the audit event is read
- **Then** old and new values are shown in full

## Out of scope here

Full-disk encryption of the licensee host (documented recommendation); customer-managed keys.

## Open questions

- Encryption at rest for the database volume is the licensee's platform; the product encrypts secrets and file store option is not specified.

## Test notes

backend: redaction and log scrubber tests. api: query-string rejection. ops-script: secret scan over images and logs.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence PasswordResetAndSecretsTests.PLT21_AC1_GivenSecretsEntered_WhenLogsAuditAndUrlsScanned_ThenNoSecretValues
- AC2: evidence deploy/Caddyfile (plain HTTP redirected 308 to WW_PUBLIC_URL; packaging lint E4); deviation (D77) - TLS from the services to the database and the mail server is licensee configuration (database TLS needs licensee certificates) and was not exercised; follow-on: licensee install configuration; decision D77
- AC3: evidence PasswordResetAndSecretsTests.PLT21_AC1_GivenSecretsEntered_WhenLogsAuditAndUrlsScanned_ThenNoSecretValues (asserts app.tenant_configuration.mail_secret_enc is ciphertext, PLT-21 AC3); MailDeliveryTests.PLT28_AC2_GivenSavedSecret_WhenReopenedAndExported_ThenSecretNeverAppears; SsoTests.PLT14_AC5_AC6_GivenProviderEdits_WhenSaved_ThenSecretNeverShownAuditedAndSamlRefused (client_secret_enc). Note: Data Protection keys are unencrypted at the key path (licensee volume protection, Tier 2 candidate in the D84 list)
- AC4: evidence PasswordResetAndSecretsTests.PLT21_AC4_GivenAllRoutes_WhenScanned_ThenNoSecretInQueryString
- AC5: evidence PasswordResetAndSecretsTests.PLT21_AC5_GivenBusinessValueChange_WhenAuditRead_ThenOldAndNewShownInFull
- Note: AC1: the diagnostic bundle is covered by the packaged artifact scan (R6a, E4).
