---
id: PLT-43
title: "Operator console, no tenant data by default"
module: PLT
priority: Must
phase: 1a
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["DH10", "A3", "A19"]
owner-overlap: "Owner. PLT-44 provisioning, PLT-48 support grants (not built)."
screens: ["scr-plt-tenant-list", "scr-plt-tenant-add", "scr-plt-tenant-detail", "scr-plt-operator-list", "scr-plt-operator-form"]
components: []
---

# PLT-43 - Operator console, no tenant data by default

## Requirement

Verbatim from the Module H table (priority column: Must (1a design; used when hosting starts); source: SME:PN; open question: DH10):

> **Operator console** for the platform operator, separate from tenant administrators: create, suspend, reactivate and offboard tenants; see health, usage and storage per tenant. The operator has **no access to tenant data by default**

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair: separate realm, separate DB role (ww_operator), sees only registry, counters and health; no grants on tenant tables [V Consult_Priya_Nair s1; arch_decisions_brief A3].
- Walter Fontaine: the operator has no tenant audit access by default; operator metadata only [V Consult_Walter_Fontaine s8; Consult_Priya_Nair s7].

## Acceptance

### PLT-43-AC1: Tenant lifecycle

- **Given** an operator
- **When** creates, suspends, reactivates and offboards (starts offboarding) a tenant with a reason
- **Then** each is a logged lifecycle event; the list shows name, code, status, user count, site count and storage with status as text and icon

### PLT-43-AC2: Suspend mid-session

- **Given** tenant sessions active
- **When** the operator suspends the tenant
- **Then** users cannot sign in, sessions end on next request, background work pauses and the data is intact

### PLT-43-AC3: No tenant data (negative)

- **Given** an operator signed in
- **When** they try to open a tenant's work, assets, audit rows or files by UI or API
- **Then** denied (403) and logged; the console offers none

### PLT-43-AC4: Database role

- **Given** a connection as ww_operator
- **When** it queries tenant data tables
- **Then** permission denied

### PLT-43-AC5: Operator MFA required

- **Given** an operator account with no second factor
- **When** sign-in to the console
- **Then** refused

### PLT-43-AC6: Separate realm

- **Given** operator and tenant users
- **When** the tenant user list is viewed
- **Then** operator accounts never appear there; a tenant user's credentials do not sign in to /operator

### PLT-43-AC7: Deactivation not deletion

- **Given** an operator deactivated
- **When** they sign in
- **Then** refused and the account is kept

### PLT-43-AC8: Installed mode (edge)

- **Given** installed-mode deployment
- **When** console routes requested
- **Then** design exists but is used only when hosting starts; routes are disabled or limited to the bootstrap operator per configuration

## Out of scope here

Support access grants (PLT-48), cross-tenant monitoring (PLT-50) and usage metering (PLT-52); not built in S1.

## Open questions

- Who is the first operator in an installed deployment (bootstrap token proposal in A18)?

## Test notes

api: operator realm authorization. backend: DB role grants. e2e: console screens. ops-script: bootstrap.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence OffboardingTests.PLT43_GivenLimits_WhenOperatorEdits_ThenStoredWithBreachAgainstStorage; OperatorRealmTests.PLT43_AC1_GivenOperator_WhenListing_ThenRegistryAndCountsWithStatus
- AC2: evidence OperatorRealmTests.PLT43_AC2_GivenActiveSessions_WhenSuspended_ThenSignInRefusedSessionsEndWorkPausesDataIntact
- AC3: evidence OperatorBoundaryTests.PLT43_GivenOperatorSources_WhenScanned_ThenNoneNamesTheTenantDataContext; OperatorRealmTests.PLT43_AC3_GivenOperatorRoutes_WhenReadingAnOrganization_ThenNoTenantRowsReturned; OperatorRealmTests.PLT43_AC3_GivenOperatorSession_WhenCallingEveryStaffRoute_Then403AndLogged
- AC4: evidence OperatorBoundaryTests.PLT43_GivenOperatorSources_WhenScanned_ThenNoneNamesTheTenantDataContext
- AC5: evidence OperatorRealmTests.PLT43_AC5_GivenMfaReset_WhenTheOperatorSignsInAgain_ThenEnrolmentRequired; OperatorRealmTests.PLT43_AC5_GivenOperatorWithoutFactor_WhenSigningIn_ThenRefusedUntilEnrolled; OperatorRealmTests.PLT43_AC5_GivenWrongCredentials_WhenSigningIn_ThenGenericFailureThenLockout
- AC6: evidence OperatorRealmTests.PLT43_AC6_GivenTenantUser_WhenSigningInToOperator_ThenFailedAndOperatorsNotInTenantList
- AC7: evidence OperatorRealmTests.PLT43_AC7_GivenDeactivatedOperator_WhenSigningIn_ThenRefusedAndKept
- AC8: evidence OperatorRealmTests.PLT43_AC8_GivenInstalledModeConfiguration_WhenConsoleRequested_ThenDisabledOrBootstrapOnly
