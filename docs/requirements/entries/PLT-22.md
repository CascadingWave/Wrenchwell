---
id: PLT-22
title: "Append-only audit service"
module: PLT
priority: Must
phase: 1a
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["A7", "A6"]
owner-overlap: "Owner. WOM-30 uses it."
screens: ["scr-aud-event-list", "scr-aud-event-detail", "scr-aud-seal-list"]
components: []
---

# PLT-22 - Append-only audit service

## Requirement

Verbatim from the Module H table (priority column: Must (1a); source: STK; REG 21 CFR 11.10(e); SME:WF, PN; open question: none):

> **Append-only audit service** used by every module: who, when, what, old value, new value; the application's database role cannot change audit rows

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine: Given the app role, UPDATE or DELETE on audit is refused by the database, TRUNCATE and DROP too, and the denied attempt is recorded elsewhere; if the audit write fails the business change rolls back [V Consult_Walter_Fontaine s1, s7, 7b].
- Walter: per-org SHA-256 hash chain with a daily sealed head and a verify command; the DBA-tamper gap in the same database is stated, not hidden [V arch_decisions_brief amendments].
- 21 CFR 11.10(e): secure, computer-generated, time-stamped audit trail; changes must not obscure earlier information [V 21cfr11 mapping s1]. This is a lens, not a compliance statement.

## Acceptance

### PLT-22-AC1: Application role cannot change audit rows

- **Given** a connection as the application database role ww_app
- **When** it issues UPDATE, DELETE, TRUNCATE and DROP against the audit table
- **Then** each is refused by the database (privilege and trigger) and a denied attempt is recorded in a separate place

### PLT-22-AC2: One audit row per change

- **Given** a record edited by user A
- **When** the change commits
- **Then** exactly one audit row exists with org_id, actor, actor kind, role at the time, server time, device time if any, field, old value, new value, reason where required, request id and chain hash

### PLT-22-AC3: Audit failure rolls back

- **Given** the audit insert is forced to fail
- **When** a user saves a change
- **Then** the business change is rolled back and the user sees an error

### PLT-22-AC4: Chain verification

- **Given** a month of events
- **When** the nightly seal job and the verify command run
- **Then** the daily head is sealed and the result is intact; if a row is altered by the owner role in a test, the verify reports a break with position, raises an alert and a job failure

### PLT-22-AC5: Organization isolation

- **Given** audit events of A and B
- **When** A's auditor searches by B's record id
- **Then** no B events are returned and the record is not found

### PLT-22-AC6: Secrets redacted, business values not

- **Given** a secret field and a business field changed
- **When** the events are read
- **Then** the secret is 'redacted' and the business values are in full

### PLT-22-AC7: Read-only screens (edge)

- **Given** an auditor on the audit trail screen
- **When** they inspect all controls
- **Then** nothing allows editing or deleting; an unreadable trail is shown as unavailable, never as empty

### PLT-22-AC8: Offline retry idempotency (edge)

- **Given** the same client operation id sent twice
- **When** both arrive
- **Then** one record and one audit row exist

## Out of scope here

Signature events (WOM-51, S2); AI provenance values (columns reserved and null in S1); external notarization of the chain.

## Open questions

- Partitioning and archival cadence for audit growth (Priya risk 9).

## Test notes

backend: privilege tests as ww_app, chain tests. api: event query. ops-script: verify command and seal job. e2e: audit screens read-only.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence AuditTrailR2Tests.PLT22_AC1_GivenWwApp_WhenDroppingParentAuditTable_ThenRefusedAndTableRemains
- AC2: evidence AuditTrailR2Tests.PLT22_AC2_GivenOneUserChange_WhenAudited_ThenExactlyOneCompleteChainedRow
- AC3: evidence AuditTrailR2Tests.PLT22_AC3_GivenAuditWriteFails_WhenChangingUserThroughApi_ThenBusinessRowUnchanged; AuditTrailR2Tests.PLT22_AC4_GivenChainHeadAdvancedOutsideTheApp_WhenVerifying_ThenSequenceGapFoundAtPosition
- AC4: evidence AuditTrailR2Tests.PLT22_AC4_GivenChainHeadAdvancedOutsideTheApp_WhenVerifying_ThenSequenceGapFoundAtPosition; AuditTrailR2Tests.PLT22_AC4_GivenTamperedRow_WhenVerifyingAndRunningNightly_ThenBreakAtExactSeqAndFailedJob; records-r2.spec.ts: 'PLT-22 AC4: verify chain now records an intact result'
- AC5: evidence AuditTrailR2Tests.PLT22_AC5_GivenAuditorOfA_WhenQueryingOrgBEntitiesAndEvents_ThenNothingAnd404
- AC6: evidence AuditTrailR2Tests.PLT22_AC6_GivenSecretLookingMembers_WhenWrittenThroughAuditWriter_ThenStoredRedactedBusinessValuesFull
- AC7: evidence RecordsRouteSurfaceTests.PLT22_AC7_GivenApiEndpoints_WhenInspectingAuditSurface_ThenNoEditOrDeleteRoutes; records.spec.ts: 'scr-aud-event-detail is read only (PLT-22 AC7) (describe block)'
- AC8: evidence R6dClosureTests.PLT22_AC8_GivenSameClientOperationIdTwice_WhenBothArrive_ThenOneRecordAndOneAuditRow
- Review fix round 1 (D88, SR1): the audit viewer needs audit.view on all sites - ExportSiteScopeTests.R6h_SR1_GivenAuditViewLimitedToOneSite_WhenSearchingOpeningOrExportingEvents_ThenForbidden
