---
id: PLT-18
title: "Qualification records and teams"
module: PLT
priority: Must
phase: 1a
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["D6"]
owner-overlap: "Owner (data). WOM-11 shows the assignment warning."
screens: ["scr-idn-user-list", "scr-idn-user-detail", "scr-idn-team-list", "scr-idn-team-form", "ref-idn-qualification-types"]
components: []
---

# PLT-18 - Qualification records and teams

## Requirement

Verbatim from the Module H table (priority column: Must (1a); source: DEC D6; CMP 1/4 (Fiix certification tracking); open question: none):

> **Qualification record** on each person (D6) and teams or groups for assignment and permissions

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine: qualification = type, number or evidence, expiry, issuer, verified_by; edit history; expiry computed, never auto-deleted; warning at assignment only (D6), and overridden warnings are logged [V Consult_Walter_Fontaine s4].
- Marcus Delacroix: teams are used for assignment and permissions [SME].

## Acceptance

### PLT-18-AC1: Add and edit a qualification

- **Given** an administrator
- **When** adds a qualification with type, evidence reference, issuer and expiry, then edits the expiry
- **Then** the record saves, the earlier values are kept in history, and both changes are audited

### PLT-18-AC2: Status is computed

- **Given** qualifications expiring in 20 days, expired yesterday and valid in a year
- **When** the qualification status is computed
- **Then** they show expiring, expired and valid; an expired one is never deleted automatically

### PLT-18-AC3: Warning not block

- **Given** a user with an expired qualification
- **When** they are assigned to a task (via the assignment hook)
- **Then** a warning is produced and assignment is not blocked; if overridden later, the override is logged

### PLT-18-AC4: Teams

- **Given** an administrator
- **When** creates a team, adds members and uses it for a permission scope
- **Then** members gain only the team-granted permissions and removing a member removes them on the next request; both audited

### PLT-18-AC5: Other organization (negative)

- **Given** a qualification or team id of organization B
- **When** A requests it
- **Then** 404

### PLT-18-AC6: Qualification type maintenance (edge)

- **Given** a type in use
- **When** an administrator tries to delete it
- **Then** it can only be made inactive; existing records keep the type

## Out of scope here

Training management and certification workflows; the WOM-11 assignment screen (S2).

## Open questions

- Warning-expiring window (days) default.

## Test notes

backend: status calculation. api: CRUD and audit. e2e: user detail qualifications tab.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence TeamAndQualificationTests.PLT18_AC1_GivenAdministrator_WhenAddingThenEditingExpiry_ThenHistoryKeepsEarlierValues
- AC2: evidence IdentityAccessRulesTests.PLT18_AC2_GivenNoExpiry_WhenComputed_ThenValid
- AC3: evidence TeamAndQualificationTests.PLT18_AC3_GivenExpiredQualification_WhenAssigned_ThenWarningNotBlockAndOverrideLogged
- AC4: evidence TeamAndQualificationTests.PLT18_AC4_GivenTeamWithRole_WhenMemberAddedThenRemoved_ThenPermissionsFollowOnNextRequest
- AC5: evidence TeamAndQualificationTests.PLT18_AC5_GivenOrgBQualificationOrTeam_WhenOrgARequests_Then404
- AC6: evidence TeamAndQualificationTests.PLT18_AC6_GivenTypeInUse_WhenDeleteAttempted_ThenOnlyInactiveAndRecordsKeepIt
- Note: Evidence-file upload is not built: the evidence reference is the certificate number (AC1 asks for a reference); follow-on: attach via IFileService (R6c note).
- Gate 5 in-flight fix (D91, F1): team role grants and adding members to teams that carry roles pass the shared grant ceiling - R6kGrantCeilingTests.R6k_F1_PLT18_AC4_* (AC4)

## Run 9 amendment

AM-04 (Run 9 round R4, Addendum D25, D13): the PLT-18 row now also says "A record can carry a scope (a document and revision, a procedure and revision, an asset class), a role (authorized, affected, other), structured basis values, attestation ticks, an assessor, and an ended date (PEN-29). An asset class, work order template, checklist or permit template can name the qualification types it needs (PEN-30)." The earlier text above stays; this entry stays Closed. "Ended" is a stored ended_on date and a computed state, not a revocation. Built by PEN-29 and PEN-30; recorded in docs/requirements/run9-amendment-log.md.
