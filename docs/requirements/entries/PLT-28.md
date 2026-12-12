---
id: PLT-28
title: "Email through the licensee's own mail server"
module: PLT
priority: Must
phase: 1a
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["DH7", "A14", "DH8"]
owner-overlap: "Owner. PLT-27 uses it."
screens: ["scr-plt-orgsettings-detail", "scr-ntf-delivery-list", "ref-ntf-templates"]
components: []
---

# PLT-28 - Email through the licensee's own mail server

## Requirement

Verbatim from the Module H table (priority column: Must (1a); source: HO; DEC D8; SME:PN; open question: DH7):

> Email through the **licensee's own mail server or provider**; CascadingWave runs no mail or SMS service. No SMS in version one

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair: STARTTLS or implicit TLS, auth stored encrypted per tenant, test-send button, no remote images [V Consult_Priya_Nair s5].
- No SMS in version one and no CascadingWave mail service [V H-platform PLT-28].

## Acceptance

### PLT-28-AC1: Test send

- **Given** mail settings saved (host, port, TLS mode, user, secret)
- **When** an admin clicks send test email
- **Then** the outcome (sent or failed with reason) is shown and a delivery log entry exists

### PLT-28-AC2: Secret handling

- **Given** a saved mail secret
- **When** the screen is reopened and the data exported
- **Then** the secret is never shown, and never appears in an export, log or audit value

### PLT-28-AC3: Only the configured host is used (negative)

- **Given** mail settings for host H
- **When** emails are sent and the network is captured
- **Then** traffic goes to H only; no CascadingWave or third-party relay is contacted

### PLT-28-AC4: TLS failure

- **Given** the server certificate is invalid and the policy requires TLS
- **When** a send is attempted
- **Then** delivery fails with a stated reason, no plain-text fallback occurs, and the retry and dead-letter path applies

### PLT-28-AC5: Per-tenant settings (edge)

- **Given** organizations A and B with different mail servers
- **When** each sends a message
- **Then** each uses its own settings and A cannot read B's

### PLT-28-AC6: No SMS

- **Given** the notification channel options
- **When** they are inspected
- **Then** no SMS channel exists

## Out of scope here

SMS; inbound email-to-request (PLT-35, not built).

## Open questions

- None.

## Test notes

api: test-send. backend: SMTP client against in-process stub, TLS and secret tests. e2e: settings screen.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence MailDeliveryTests.PLT28_AC1_GivenMailSettings_WhenTestSent_ThenOutcomeShownAndLogged
- AC2: evidence MailDeliveryTests.PLT28_AC2_GivenSavedSecret_WhenReopenedAndExported_ThenSecretNeverAppears; R6dSecurityTests.PLT28_AC2_GivenMailSecret_WhenSavedUsedAndFailing_ThenNeverInLogs
- AC3: evidence MailDeliveryTests.PLT28_AC5_GivenTwoOrganizationsWithOwnServers_WhenEachSends_ThenEachUsesItsOwn
- AC4: evidence MailDeliveryTests.PLT28_AC4_GivenInvalidCertificateAndStartTls_WhenSending_ThenFailsWithReasonNoPlainText
- AC5: evidence MailDeliveryTests.PLT28_AC5_GivenTwoOrganizationsWithOwnServers_WhenEachSends_ThenEachUsesItsOwn
- AC6: evidence NotificationServiceTests.PLT27_AC6_PLT28_AC6_GivenChannelOptions_WhenInspected_ThenNoPushNoSms; notifications.spec.ts: 'scr-ntf-preferences (PLT-27 AC2, AC6; PLT-28 AC6) (describe block)'
