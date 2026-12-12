---
id: PLT-17
title: "Delegation"
module: PLT
priority: Should
phase: 1a-S
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["A11"]
owner-overlap: "Owner."
screens: ["scr-idn-delegation-list", "scr-idn-delegation-form"]
components: []
---

# PLT-17 - Delegation

## Requirement

Verbatim from the Module H table (priority column: Should (1a); source: SME:PN, MD; open question: none):

> **Delegation**: an approver can name a delegate for a period, logged

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix: approvals stall when an approver is away, so delegation is the fix; delegation outside the period has no effect [SME; spec fn-idn-delegation-resolution].
- Walter Fontaine: every use of a delegation is logged; a delegate must not gain the delegator's permissions beyond approvals within scope [SME].

## Acceptance

### PLT-17-AC1: Delegation in its period

- **Given** an approver names a delegate for a period
- **When** the delegate acts on the approver's approvals within scope
- **Then** the action is allowed and logged as performed by the delegate on behalf of the approver

### PLT-17-AC2: Outside the period

- **Given** the delegation ended yesterday or starts tomorrow
- **When** the delegate tries to approve
- **Then** refused

### PLT-17-AC3: Scope limit (negative)

- **Given** a delegation limited to site 1
- **When** the delegate approves at site 2
- **Then** refused

### PLT-17-AC4: Creation is audited and revocable

- **Given** an approver
- **When** creates then revokes a delegation
- **Then** both events are audited; revocation takes effect on the next request

### PLT-17-AC5: No self-approval chain (edge)

- **Given** the creator-cannot-approve rule on and a delegate who created the change
- **When** they approve it as the delegate
- **Then** refused

## Out of scope here

Out-of-office automation; delegation of sign-level (Part 11 style) signatures.

## Open questions

- Can a delegate re-delegate? Assumed no.

## Test notes

backend: delegation resolution unit tests. api: authorization. e2e: delegation form.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence DelegationTests.PLT17_AC1_GivenDelegationInPeriod_WhenDelegateApproves_ThenAllowedAndLoggedOnBehalf
- AC2: evidence DelegationTests.PLT17_AC2_GivenDelegationOutsidePeriod_WhenDelegateApproves_ThenRefused
- AC3: evidence DelegationTests.PLT17_AC3_GivenDelegationForSite1_WhenDelegateApprovesAtSite2_ThenRefused
- AC4: evidence DelegationTests.PLT17_AC4_GivenDelegation_WhenCreatedThenRevoked_ThenBothAuditedAndRevocationImmediate
- AC5: evidence DelegationTests.PLT17_AC5_GivenDelegateWhoCreatedTheChange_WhenApprovingAsDelegate_ThenRefused
- Note: The delegation edit and conflict mockup states are not built (create and revoke only); no acceptance scenario depends on them (R6c note).
- Review fix round 2 (D90, C3): a delegate acting for the creator cannot release a legal hold or approve a purge - R6j_C3_GivenHoldPlacedByDelegator_WhenDelegateReleasesOnTheirBehalf_ThenForbiddenAndHoldStays, R6j_C3_GivenPurgePolicyCreatedByDelegator_WhenDelegateApprovesOnTheirBehalf_ThenForbiddenAndStillDraft
