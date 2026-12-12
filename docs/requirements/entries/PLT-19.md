---
id: PLT-19
title: "Session timeout and IP allow-list"
module: PLT
priority: Should
phase: 1a-S
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["A10"]
owner-overlap: "Owner."
screens: ["scr-plt-orgsettings-detail", "scr-idn-user-detail", "scr-idn-role-form", "scr-idn-team-form", "scr-idn-signin", "scr-idn-account"]
components: []
---

# PLT-19 - Session timeout and IP allow-list

## Requirement

Verbatim from the Module H table (priority column: Should (1a); source: CMP 1/4 (Fiix); SME:PN; open question: none):

> Session timeout configurable; optional **IP allow-list** by user or group

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair: idle and absolute timeouts; session revoke on deactivation or role change; cookies HttpOnly, Secure, SameSite [V Consult_Priya_Nair s2].
- Rosalie Thibodeaux: a field user hates losing work; the timeout warns, allows extending, and preserves unsaved work [V spec fn-idn-session-management; SME].

## Acceptance

### PLT-19-AC1: Idle timeout

- **Given** an idle timeout set to a short value in organization settings
- **When** a user is idle beyond it
- **Then** they are warned first, may extend, and if not the session ends and they return to where they were after sign-in; unsaved work is preserved

### PLT-19-AC2: Setting change

- **Given** an admin changes the timeout
- **When** the change is saved
- **Then** the new value applies to new sessions and a configuration change entry exists

### PLT-19-AC3: IP allow-list (negative)

- **Given** a user with an allow-list of one range
- **When** they sign in from an address outside it
- **Then** sign-in is refused with a generic message and the denial is logged as a security event

### PLT-19-AC4: Allow-list by group

- **Given** a team with an allow-list
- **When** a member signs in from inside and outside
- **Then** inside succeeds, outside refused

### PLT-19-AC5: Absolute timeout and per-role override (edge)

- **Given** a role with a shorter override
- **When** a member's session reaches it
- **Then** the shorter limit applies

### PLT-19-AC6: Lockout of admins by a bad range (edge)

- **Given** an admin saves an allow-list that excludes their own address
- **When** the save is attempted
- **Then** a warning is shown and the last administrator is not locked out without the break-glass path

## Out of scope here

Concurrent session limits; device binding beyond PLT-53 badges.

## Open questions

- Default timeout values.

## Test notes

api: session behaviours and IP policy. e2e: timeout warning. backend: policy evaluation unit tests.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence core.spec.ts: 'turns on the timeout warning inside the configured warning window (C7)' (warning, countdown and extend); deviation (D77) - unsaved form values are not restored after an idle timeout; follow-on: with 1b drafts; decision D77
- AC2: evidence SessionAndIpAllowTests.PLT19_AC2_GivenIdleTimeoutChanged_WhenNewSessionStarts_ThenNewValueApplies
- AC3: evidence SessionAndIpAllowTests.PLT19_AC3_GivenUserAllowList_WhenSigningInFromOutside_ThenGenericRefusalAndSecurityEvent
- AC4: evidence SessionAndIpAllowTests.PLT19_AC4_GivenTeamAllowList_WhenMemberSignsInInsideAndOutside_ThenInsideSucceedsOutsideRefused
- AC5: evidence SessionAndIpAllowTests.PLT19_AC5_GivenRoleWithShorterOverride_WhenSessionReachesIt_ThenShorterLimitApplies
- AC6: evidence SessionAndIpAllowTests.PLT19_AC6_GivenRangeExcludingOwnAddress_WhenSaved_ThenWarningAndLastAdminNeverLockedOut
