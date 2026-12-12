---
id: PLT-23
title: "Retention engine with legal hold"
module: PLT
priority: Must
phase: 1a
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["D10", "D10a", "A8"]
owner-overlap: "Owner. WOM-49 holds the default periods as data."
screens: ["scr-aud-policy-list", "scr-aud-policy-detail", "scr-aud-stamp-list", "scr-aud-hold-list", "scr-aud-hold-form", "scr-aud-purge-list", "scr-aud-purge-add", "scr-aud-purge-detail"]
components: []
---

# PLT-23 - Retention engine with legal hold

## Requirement

Verbatim from the Module H table (priority column: Must (1a); source: DEC D10; REG (see WOM-49); open question: none):

> **Retention engine** (WOM-49): retention per record type, legal hold, no user delete inside retention, default after expiry is keep

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine: retain_until is stamped at the trigger and a later shorter rule never shrinks it; longest applicable rule wins; holds beat expiry; default after expiry is keep, the engine only marks 'eligible, kept'; purge needs an approved policy, dry run and a purge record [V Consult_Walter_Fontaine s2; arch_decisions_brief amendments].
- Walter: delete must be refused through screen, API, bulk import 'replace' and cascade from a parent, and each refusal is audited [V Consult_Walter_Fontaine s7 item 6; spec fn-aud-retention-guard].
- Priya Nair: backups taken before a purge still contain the purged records; state it [V Consult_Walter_Fontaine s8; spec scr-aud-purge-detail]. The retention periods quoted in WOM-49 were not independently checked against regulation text in this task [U].

## Acceptance

### PLT-23-AC1: Delete inside retention is refused and audited

- **Given** a governed record (for example an asset document) inside its retention period
- **When** any user including an administrator requests delete by screen, API call, CSV import 'replace' and cascade from a parent
- **Then** every attempt is refused, the record remains, and a denied-delete audit event exists for each; no screen offers a delete action

### PLT-23-AC2: Database guard

- **Given** a connection as ww_app
- **When** it issues DELETE on a governed table directly
- **Then** the delete trigger consults the engine and refuses it

### PLT-23-AC3: Expiry without purge policy

- **Given** retention has expired and no purge policy exists
- **When** the nightly eligibility job runs
- **Then** the record is shown as 'eligible, kept' and is not offered for deletion

### PLT-23-AC4: Legal hold beats expiry

- **Given** a hold placed after expiry but before a purge runs
- **When** a purge is executed
- **Then** the held records are refused and the hold, its reason and who placed it are audited; release needs a permission and a reason (and a different person when creator-cannot-approve is on)

### PLT-23-AC5: Shorter rule does not shrink

- **Given** records stamped under a 3-year rule and the rule changed to 1 year
- **When** the stamps are read
- **Then** existing retain-until dates are unchanged and a new rule version exists; an organization override may lengthen but not shorten a regulatory default

### PLT-23-AC6: Purge workflow

- **Given** an approved purge policy covering only expired, unheld records
- **When** dry run then execute
- **Then** the dry run changes nothing and shows counts; execution requires a prior preview and approval by a named role; a purge record (type, count, rule version, approver, time, manifest hash) and an audit event are written

### PLT-23-AC7: Holds on deactivated users and retired assets (edge)

- **Given** a hold targeting a deactivated user and a retired asset
- **When** purge is attempted
- **Then** both are protected

### PLT-23-AC8: Organization isolation (negative)

- **Given** A's admin
- **When** reads or releases B's hold by id
- **Then** 404

## Out of scope here

Pack-specific periods (permit, DVIR, refrigerant) seeded as pack data in S2 onward; personal-data erasure (counsel).

## Open questions

- Platform default retention periods for S1 record types are not given in the BR; Walter wants audit rows kept at least as long as the record they describe [V Consult_Walter_Fontaine s2].

## Test notes

backend: retention guard, stamping, eligibility and purge tests. api: delete refusal on every governed route. ops-script: DB trigger test as ww_app. e2e: hold and policy screens.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence R6dClosureTests.PLT23_AC1_GivenGovernedDocument_WhenDeletedByApiImportReplaceAndCascade_ThenRefusedKeptAndEachDenialAudited
- AC2: evidence RecordsRouteSurfaceTests.PLT23_AC2_GivenApiEndpoints_WhenInspecting_ThenNoDeleteRouteExists; RetentionTests.PLT23_AC1_AC2_GivenGovernedRecord_WhenDeletedAsWwApp_ThenWW002AndRowRemains
- AC3: evidence RetentionTests.PLT23_AC3_GivenExpiredStamp_WhenEligibilityRuns_ThenEligibleKeptAndRecordStays
- AC4: evidence RetentionTests.PLT23_AC4_AC6_GivenPurgeWorkflow_WhenExecuted_ThenOnlyEligibleUnheldPurgedWithRecordAndAudit
- AC5: evidence RetentionTests.PLT23_AC5_GivenLongThenShortOverride_WhenRestamped_ThenRetainUntilUnchangedAndTriggerRefusesShortening
- AC6: evidence RetentionTests.PLT23_AC4_AC6_GivenPurgeWorkflow_WhenExecuted_ThenOnlyEligibleUnheldPurgedWithRecordAndAudit
- AC7: evidence RetentionTests.PLT23_AC7_GivenHoldOnDeactivatedUser_WhenEligibilityRuns_ThenHeld
- AC8: evidence RetentionTests.PLT23_AC8_GivenOrgBHold_WhenOrgAAdminViewsOrReleases_Then404
- Review fix round 2 (D90, C3): hold release and purge approval keep two-person control through delegations - R6j_C3_* (2 tests)

## Run 9 wording amendment (AM-11)

Amended text (AM-11, Run 9; docs/requirements/run9-amendment-log.md): "**Retention engine** (WOM-49): retention per record type, legal hold, no user delete inside retention, default after expiry is keep, retention anchors (PEN-16), a source floor with recorded acknowledgment (PEN-15), and audit rows that follow the longest record they cover"

Amended by AM-11 (Run 9); built by PEN-15 and PEN-16.
