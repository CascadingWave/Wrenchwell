---
id: PLT-15
title: "Users deactivated, never deleted"
module: PLT
priority: Must
phase: 1a
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["D10", "A5"]
owner-overlap: "Owner. PLT-16 role changes; WOM-49 retention."
screens: ["scr-idn-user-list", "scr-idn-user-add", "scr-idn-user-detail", "scr-idn-invitation-accept"]
components: []
---

# PLT-15 - Users deactivated, never deleted

## Requirement

Verbatim from the Module H table (priority column: Must (1a); source: REG 21 CFR 11.100(a); WOM-49; SME:WF; open question: none):

> Users are **deactivated, never deleted**; invitations, role changes and deactivation are logged

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine: a deactivated user cannot sign in but audit and signatures still show them; email reuse by a different person must not re-point history (key on user_id); reactivation is audited [V Consult_Walter_Fontaine s4].
- Priya Nair: privacy and erasure tension is parked; position is keep the record and escalate to counsel, no decision here [V Consult_Priya_Nair s7; arch_decisions_brief].

## Acceptance

### PLT-15-AC1: No delete path

- **Given** any user record
- **When** a delete is attempted from the screens or by DELETE on the API
- **Then** no delete action exists; the API refuses and the attempt is audited

### PLT-15-AC2: Deactivation effects

- **Given** a user with an active session, a badge and an API key they own
- **When** an administrator deactivates the user with a reason
- **Then** the next request of the session is refused, the badge and keys stop working, the account name and identifier remain on all history, and the event is audited

### PLT-15-AC3: Invitation and role-change logging

- **Given** an administrator
- **When** invites a user, changes the role, and withdraws another invitation
- **Then** each action appears as an audit event with actor, time and old and new values

### PLT-15-AC4: Email reuse does not re-point history

- **Given** a deactivated user's email later used by a new person
- **When** the new user is created
- **Then** history still resolves to the original person by permanent identifier

### PLT-15-AC5: Reactivation

- **Given** a deactivated user
- **When** an administrator reactivates them with a reason
- **Then** the account works again and the event is audited

### PLT-15-AC6: Last administrator (edge)

- **Given** the only active administrator
- **When** they try to deactivate themselves
- **Then** refused (see PLT-16 last-admin rule)

### PLT-15-AC7: Other organization (negative)

- **Given** a user id of organization B
- **When** A's administrator opens or deactivates it
- **Then** 404

## Out of scope here

Personal-data erasure or pseudonymization (counsel question, not decided).

## Open questions

- Policy for erasure requests is open and routed to counsel.

## Test notes

api: lifecycle and no-delete. backend: session revocation. e2e: user list and detail.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence R6dIdentityGapTests.PLT15_AC1_GivenUser_WhenDeleteAttemptedByApi_ThenNoDeletePathRefused405AndAudited
- AC2: evidence R6dIdentityGapTests.PLT15_AC2_GivenUserWithSessionKeyAndBadge_WhenDeactivated_ThenNextRequestRefusedKeysAndBadgeStopAndHistoryKept
- AC3: evidence R6dIdentityGapTests.PLT15_AC3_GivenAdministrator_WhenInvitingChangingRoleAndWithdrawingAnotherInvitation_ThenEachAuditedWithActorTimeOldAndNewValues (invitation withdrawal built in R6, D83); deviation (D77) - a role change is recorded as two events (grant and revoke), not one event with old and new values; follow-on: single role-change event; decision D77
- AC4: evidence R6dIdentityGapTests.PLT15_AC4_GivenDeactivatedUsersEmailReused_WhenNewUserCreated_ThenHistoryStillResolvesToOriginal
- AC5: evidence CarryOverR4Tests.PLT15_AC5_GivenDeactivatedUser_WhenReactivated_ThenSignsInAgainAndAudited
- AC6: evidence IdentityApiTests.PLT15_GivenUserAdministration_WhenDeactivating_ThenSelf403_NoReason422_LastAdmin409_DeactivatedCannotSignIn
- AC7: evidence R6dIdentityGapTests.PLT15_AC7_GivenUserOfOtherOrganization_WhenDeactivated_Then404AndNothingChangedInB
- Review fix round 2 (D90, C1): an invite attaching a role beyond the inviter's own grants is refused before any user, invitation or link is created - R6jRoleCeilingTests.R6j_C1_GivenSiteLimitedUserAdministrator_WhenInvitingWithAdministratorOnAllSites_ThenForbiddenAndNoUserInvitationOrGrant
- Gate 5 in-flight fix (D91, F7): an invitation with an unknown or retired role answers 422 on roleId before the ceiling, nothing created - R6kGrantCeilingTests.R6k_F7_* (evidence for AC3 invitation logging path; the test name carries a PLT-15 AC1 tag by mistake, AC1 is "No delete path")
