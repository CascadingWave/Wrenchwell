---
id: PLT-09
title: "Multi-tenant platform with database-level isolation"
module: PLT
priority: Must
phase: 1a
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["DH2", "A2", "A3", "A4"]
owner-overlap: "Owner. PLT-10 tests it; PLT-43 and PLT-46 build on it."
screens: ["scr-plt-tenant-detail"]
components: []
---

# PLT-09 - Multi-tenant platform with database-level isolation

## Requirement

Verbatim from the Module H table (priority column: Must (1a); source: STK (tenant key with row-level isolation); DEC DH2; SME:PN; open question: none):

> **Multi-tenant platform** (decided 2026-10-30): one installation serves several tenants (customers or business units), each with its own organizations, sites, users, configuration and data; a tenant key on every record and database-level isolation

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair: org_id IS the tenant key (amended A2/A3); context set with SET LOCAL per request inside the transaction; unset context means zero rows; never trust a client header unless it matches the authenticated principal [V Consult_Priya_Nair s1; arch_decisions_brief amendments].
- Priya: gotchas are views not security_invoker, SECURITY DEFINER functions, FTS indexes, file paths and cache keys without org, unique constraints not per-org [V s1].
- Walter Fontaine: a denied cross-tenant attempt is an audit event in the requester's tenant [V spec fn-plt-tenant-isolation].

## Acceptance

### PLT-09-AC1: Cross-tenant access returns not found

- **Given** organizations A and B, each with a user 'ops@x.test' and records
- **When** a user of A requests a record id belonging to B by read, update, delete, export and attachment URL
- **Then** every response is 404 with an identical body to a nonexistent id (no existence leak) and a denied event is audited in A

### PLT-09-AC2: Unset context fails closed

- **Given** a database session as the application role with app.org_id unset
- **When** SELECT and INSERT are attempted on a tenant table
- **Then** SELECT returns zero rows and INSERT is refused; a request whose organization cannot be resolved is rejected, never defaulted

### PLT-09-AC3: Pooled connection does not leak (edge)

- **Given** a pooled connection serves a request for A then a request for B
- **When** B reads its records
- **Then** no A rows are visible and the setting from A is not present (transaction-scoped)

### PLT-09-AC4: Suspended organization

- **Given** organization A suspended by the operator
- **When** A's users sign in
- **Then** sign-in is refused and A's data is intact

### PLT-09-AC5: Same email in two tenants

- **Given** ops@x.test exists in A and in B
- **When** each signs in
- **Then** each sees only their own organization and sessions are bound to their organization

### PLT-09-AC6: Composite uniqueness is per organization

- **Given** an asset tag 'P-100' exists in A
- **When** B creates an asset tag 'P-100'
- **Then** it succeeds; within A a duplicate is refused

## Out of scope here

Per-tenant restore (PLT-46); operator view (PLT-43).

## Open questions

- Naming: the BR text says 'tenants with their own organizations'; the amendment fixes org_id as the tenant and business units as sites. Confirm no customer needs organizations nested under a tenant [V arch_decisions_brief amendment A2/A3].

## Test notes

backend: RLS and context tests as ww_app. api: 404 behaviours. e2e: two-org sign-in. ops-script: catalog check that every tenant table has FORCE RLS.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence AssetIsolationTests.PLT09_AC1_GivenOrgBRecords_WhenOrgAReadsOrWritesByIdThroughApi_Then404IdenticalAndNothingWritten
- AC2: evidence AssetIsolationTests.PLT09_GivenAssetTable_WhenContextAReadsUpdatesOrInsertsBRows_ThenRlsRefuses; AssetRecordIsolationTests.PLT09_GivenAssetRecordTable_WhenContextAReadsUpdatesOrInsertsBRows_ThenRlsRefuses; IdentityAccessIsolationTests.PLT09_GivenR6IdentityTable_WhenContextAReadsUpdatesOrInsertsBRows_ThenRlsRefuses
- AC3: evidence RowLevelSecurityTests.PLT09_AC3_GivenPooledConnection_WhenScopeAThenScopeB_ThenNoContextOrRowsOfALeak
- AC4: evidence IdentityApiTests.PLT09_AC4_GivenSuspendedOrganization_WhenSigningIn_Then403OrgInactive
- AC5: evidence IdentityApiTests.PLT09_AC5_GivenSameEmailInTwoOrganizations_WhenEachSignsIn_ThenEachLandsInTheirOwnOrganization
- AC6: evidence AssetRecordTests.AST05_S2_S3_PLT09_AC6_GivenLiveTag_WhenDuplicateSaved_ThenRefused_OtherOrgAllowed_AndReusableAfterRetire
