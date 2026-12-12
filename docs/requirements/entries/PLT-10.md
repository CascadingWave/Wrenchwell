---
id: PLT-10
title: "Isolation tests with a failing negative control"
module: PLT
priority: Must
phase: 1a
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["DH2", "A3", "A25"]
owner-overlap: "Owner (build gate)."
screens: ["non-screen function"]
components: []
---

# PLT-10 - Isolation tests with a failing negative control

## Requirement

Verbatim from the Module H table (priority column: Must (1a); source: STK; SME:PN; open question: none):

> **Isolation tests with a negative control** (cross-tenant read, write and export attempts that must fail) run on every build

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair: a test that cannot fail proves nothing; the negative control disables RLS on one table in a test copy and the cross-tenant test must FAIL [V Consult_Priya_Nair 'Given/When/Then additions' PLT-10]. A new tenant table without a policy must fail the build.
- Stack rules: the isolation suite runs cross-org read, write, export and API tests, each with a failing negative control [V Wrenchwell_Stack_Rules s3].

## Acceptance

### PLT-10-AC1: Cross-tenant attempts all fail

- **Given** the isolation suite on every build
- **When** it runs cross-tenant read, write, export and API attempts as organization A against B's data
- **Then** every attempt is refused or returns nothing, and the suite passes

### PLT-10-AC2: Negative control must fail

- **Given** a deliberately un-isolated test table (RLS disabled) in a test copy of the schema
- **When** the same cross-tenant tests run against it
- **Then** the cross-tenant test FAILS (leak detected); if it does not fail, the overall build fails

### PLT-10-AC3: New table without policy fails the build

- **Given** a migration adding a tenant-owned table (org_id column) without ENABLE and FORCE ROW LEVEL SECURITY and a policy
- **When** the structural check runs in CI
- **Then** the build fails naming the table

### PLT-10-AC4: Workers, exports and views are covered

- **Given** a worker job, an export job and a reporting view running with organization A context
- **When** each is queried for B's identifiers
- **Then** none returns B rows; a worker with no organization context sees nothing

### PLT-10-AC5: Runs on every build (edge)

- **Given** a pipeline run
- **When** the build is executed
- **Then** the isolation suite is a required step and its result is part of the Gate 5 package

## Out of scope here

Penetration testing; performance testing of RLS.

## Open questions

- None.

## Test notes

backend: isolation suite plus negative control plus catalog structural test. ops-script: CI wiring check.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence ExportTests.PLT24_AC3_GivenOrgBRecordId_WhenOrgAExports_Then404AndNoManifest; IdentityApiTests.PLT09_AC1_GivenAdminOfA_WhenGettingUserOfB_Then404IdenticalToRandomId_AndAccessDeniedAuditedInA; RowLevelSecurityTests.NC2_GivenCopyWithoutRls_WhenReadWithContextA_ThenCopyLeaksB_ButRealTableDoesNot
- AC2: evidence RowLevelSecurityTests.NC2_GivenCopyWithoutRls_WhenReadWithContextA_ThenCopyLeaksB_ButRealTableDoesNot
- AC3: evidence CatalogGuardTests.G1_GivenRealSchema_WhenGuardRuns_ThenNoOrgTableLacksForcedRls; CatalogGuardTests.NC1_GivenUnisolatedProbeInTenantSchema_WhenG1Runs_ThenProbeIsDetected_AndAfterDropNothingIs; CatalogGuardTests.NC_GivenRlsTableWithoutPolicyAndPublicGrant_WhenG2AndG5Run_ThenBothAreReported
- AC4: evidence CarryOverR4Tests.PLT10_AC4_GivenReportingViews_WhenReadAsOrgA_ThenNoOrgBRows
- AC5: deviation (D77) - there is no CI pipeline in the repository; the isolation suite and the FORCE RLS guard (CatalogGuardTests) run in the suite of record on every integrator build (Integration 485/485 at the final run); follow-on: hosted CI pipeline; decision D77
