---
id: PLT-05
title: "About screen and diagnostic bundle"
module: PLT
priority: Should
phase: 1a-S
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["DH6", "DH8"]
owner-overlap: "Owner."
screens: ["scr-plt-about"]
components: []
---

# PLT-05 - About screen and diagnostic bundle

## Requirement

Verbatim from the Module H table (priority column: Should (1a); source: SME:PN; open question: DH6):

> About screen shows product version, licensee name and build; a **diagnostic bundle** an admin can export with sensitive data removed

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair: support for licensee-operated installs depends on an exportable bundle with secrets stripped [SME].
- Walter Fontaine: the export is itself a recorded event [V spec scr-plt-about].

## Acceptance

### PLT-05-AC1: About shows identity of the install

- **Given** any signed-in user
- **When** About is opened
- **Then** product version, build, licensee name and deployment mode are shown, and there is no licence key, expiry or activation field

### PLT-05-AC2: Diagnostic bundle is clean

- **Given** an admin and an installation with mail password, API keys and tenant data present
- **When** the diagnostic bundle is exported
- **Then** the bundle holds versions, configuration with secrets removed, job failures and logs with sensitive data removed; a scan finds no password, token or business record content; an export manifest entry and audit event exist; nothing is transmitted anywhere

### PLT-05-AC3: Non-admin cannot export (negative)

- **Given** a user without the administer permission
- **When** they call the bundle export endpoint
- **Then** the call is refused with 403 and a permission-denied event is logged

### PLT-05-AC4: Bundle is scoped to the organization (edge)

- **Given** two organizations A and B on one installation, admin of A
- **When** the bundle is exported
- **Then** it contains no job failures or logs of B

## Out of scope here

Automatic upload of diagnostics anywhere; operator cross-tenant diagnostics.

## Open questions

- Whether a platform-level bundle (all tenants) is needed for hosted support is for PLT-43/48 (not in S1).

## Test notes

e2e: About screen and export. backend: redaction test. api: authorization and org scoping.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence OperationsTests.PLT05_AC1_PLT42_AC1_GivenAnyUser_WhenAboutOpened_ThenIdentityShownWithoutLicenceFields
- AC2: evidence OperationsTests.PLT05_AC2_AC4_GivenSecretsAndTwoOrganizations_WhenBundleExported_ThenCleanAndScoped
- AC3: evidence OperationsTests.PLT05_AC3_GivenNonAdmin_WhenBundleRequested_Then403AndDeniedEventLogged
- AC4: evidence OperationsTests.PLT05_AC2_AC4_GivenSecretsAndTwoOrganizations_WhenBundleExported_ThenCleanAndScoped
