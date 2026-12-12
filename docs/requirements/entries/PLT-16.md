---
id: PLT-16
title: "Roles and permissions per action and site"
module: PLT
priority: Must
phase: 1a
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["DH4", "A11", "D12"]
owner-overlap: "Owner. WOM-41 lists the baseline roles."
screens: ["scr-idn-user-list", "scr-idn-user-add", "scr-idn-user-detail", "scr-idn-role-list", "scr-idn-role-form"]
components: []
---

# PLT-16 - Roles and permissions per action and site

## Requirement

Verbatim from the Module H table (priority column: Must (1a); source: CMP 4/4; SME:PN, WF; open question: DH4):

> **Roles and permissions**: baseline roles (WOM-41) and custom roles; permission per action (view, create, edit, approve, sign, close, export, administer) and per site

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine: sign, approve, close and export are separate from edit; no self-grant; the last administrator cannot be removed; role assignment history with effective dates so an auditor can ask 'was he allowed then' [V Consult_Walter_Fontaine s4].
- Priya Nair: sessions are revoked on role change; custom roles from the start [V Consult_Priya_Nair s2; H-platform DH4].

## Acceptance

### PLT-16-AC1: Permission per action and site

- **Given** a user with the Technician role at site 1 only
- **When** they attempt view, create, edit, approve, sign, close, export and administer actions at site 1 and site 2
- **Then** only the granted actions at site 1 succeed; everything else is refused and a permission-denied event is audited

### PLT-16-AC2: Edit does not imply approve or export

- **Given** a role with edit but not approve, sign, close or export
- **When** the user attempts each
- **Then** approve, sign, close and export are refused

### PLT-16-AC3: Custom role

- **Given** an administrator
- **When** creates a custom role with a chosen set of actions and assigns it to a user for a site
- **Then** the permissions take effect on the user's next request and the role change is audited

### PLT-16-AC4: No self-grant (negative)

- **Given** an administrator
- **When** tries to grant themselves a role, widen their own site scope or approve their own role change
- **Then** refused and audited

### PLT-16-AC5: Last administrator

- **Given** the only active administrator
- **When** they try to remove their own role or another admin removes it
- **Then** refused

### PLT-16-AC6: Effective access as of a date

- **Given** a user whose role was removed last month
- **When** the as-of report is run for a date before the removal
- **Then** it shows the permissions the person held on that date

### PLT-16-AC7: Baseline roles exist

- **Given** a new organization
- **When** the role list opens
- **Then** the WOM-41 roles exist as baseline: Requester, Technician, Planner/Scheduler, Supervisor/Approver, Storeroom, Administrator, Read-only/Auditor [V Business_Requirements WOM-41]

### PLT-16-AC8: Role on a role of another organization (negative)

- **Given** a role id from organization B
- **When** A's admin assigns it
- **Then** 404

## Out of scope here

Creator-cannot-approve workflow enforcement in other modules (the rule flag lives here, enforced where changes are approved).

## Open questions

- Is the creator-cannot-approve rule default on or off? Spec says 'while the rule is on'.

## Test notes

backend: authorization policy matrix tests. api: 403/404. e2e: role form and user detail.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence R6dIdentityGapTests.PLT16_AC1_GivenTechnicianAtSiteOneOnly_WhenAttemptingEachActionAtBothSites_ThenOnlyGrantedSiteOneActionsSucceedAndDenialsAudited; deviation (D77) - a create at an out-of-scope site answers 422 at the site field (no permission-denied event), and there is no sign action in S1; follow-on: sign actions with S2 records; decision D77
- AC2: evidence R6dIdentityGapTests.PLT16_AC2_GivenRoleWithEditButNotApproveOrExport_WhenAttemptingEach_ThenOnlyEditSucceeds
- AC3: evidence R6dIdentityGapTests.PLT16_AC3_GivenCustomRoleAssignedForSite_WhenUsersNextRequest_ThenPermissionsInEffectAtThatSiteAndAudited
- AC4: evidence R6dIdentityGapTests.PLT16_AC4_GivenAdministrator_WhenGrantingOrWideningOwnAccess_ThenRefusedAndAudited; RoleSelfWidenTests.PLT16_AC4_GivenEditorHoldsRole_WhenAddingPermissionsToIt_ThenRefusedAndUnchanged (D81); deviation (D77) - no approval step for role changes in S1 (self-grant, self-widen and self-revoke are refused and audited); follow-on: approval workflow for role changes; decision D77
- AC5: evidence R6dIdentityGapTests.PLT16_AC5_GivenOnlyActiveAdministrator_WhenRemovingTheirRole_ThenRefused
- AC6: evidence CarryOverR4Tests.PLT16_AC6_GivenAssignmentMadeToday_WhenAskingAsOfYesterdayAndToday_ThenOnlyTodayHasPermissions
- AC7: evidence R6dIdentityGapTests.PLT16_AC7_GivenNewOrganization_WhenRoleListOpens_ThenBaselineRolesExist
- AC8: evidence R6dIdentityGapTests.PLT16_AC8_GivenRoleIdOfOtherOrganization_WhenAssigned_ThenRefusedLikeUnknownRoleAndNothingWritten; deviation (D77) - another organization's role id in a request body answers 422 at roleId, identical to an unknown id (not 404: the id is not in the address); follow-on: none planned; decision D77
- Review fix round 2 (D90, C1): role grants have a ceiling - a person grants only roles whose permissions they hold on the requested scope; all-sites grants need users.administer on all sites - R6jRoleCeilingTests (R6j_C1_* x5)
- Gate 5 in-flight fix (D91, F2, F3): permissions added to a role must be held by the editor on all sites; a named-site grant needs users.administer on those sites - R6kGrantCeilingTests.R6k_F2_PLT16_AC4_* and R6k_F3_* (AC4; the F3 test name carries a PLT-15 AC1 tag, its subject is AC4 self-grant/escalation)
