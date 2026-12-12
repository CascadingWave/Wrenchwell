---
id: PLT-53
title: "Operator and driver role (badge QR plus PIN)"
module: PLT
priority: Must
phase: 1a
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["DR2", "P2", "A10"]
owner-overlap: "Owner. MOB-22 references it; PLT-13 conflict is recorded."
screens: ["scr-idn-user-list", "scr-idn-user-add", "scr-idn-user-detail", "scr-idn-role-list", "scr-idn-role-form", "scr-idn-badge-signin", "scr-idn-account"]
components: []
---

# PLT-53 - Operator and driver role (badge QR plus PIN)

## Requirement

Verbatim from the Module H table (priority column: Must (1a); source: Panel review 1; REG 1910.178(q)(7), 396.11(a); SME:TB, RT, PN; MOB-22; open question: DR2):

> **Operator and driver role**: a limited role for people who do pre-use inspections, daily vehicle reports and requests but are not maintenance staff; sign-in by QR scan plus PIN on a shared or personal device; no per-seat limits (P2)

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux: three steps and about ten seconds, large controls; PIN brute force, shared badge photos, shared-device leakage, PIN reuse (disallow 1234 and repeated digits) [V Consult_Rosalie s4].
- Priya Nair: QR plus PIN is a weaker factor, so restrict to a minimal role, device-bound token, rate-limited PIN, no admin or export rights [V Consult_Priya_Nair s2].
- Exemption: operator/driver users are exempt from MFA by design (A10 amendment); the conflict with PLT-13 was flagged by Priya and Rosalie and the decision is reversible [V arch_decisions_brief amendments; spec IdentityAndAccess s10]. Badge sign-in does not satisfy a signature requirement (needs full credentials, MOB-18).
- The BR cites 1910.178(q)(7) and 396.11(a); not re-read in this task [U].

## Acceptance

### PLT-53-AC1: Badge plus PIN sign-in

- **Given** an operator with the limited role and a valid badge QR token
- **When** they scan the badge and enter the correct PIN
- **Then** they sign in within about three steps and see only inspect and report functions for their sites

### PLT-53-AC2: Lockout

- **Given** five wrong PINs
- **When** submitted on a device
- **Then** the badge is locked on that device, an audit event is written and a supervisor notice is created

### PLT-53-AC3: Idle device

- **Given** a signed-in shared device idle past the short timeout
- **When** someone touches it
- **Then** the PIN is required again

### PLT-53-AC4: Revoked badge

- **Given** a badge revoked by an administrator
- **When** it is scanned
- **Then** sign-in is refused at once

### PLT-53-AC5: Token is opaque (negative)

- **Given** a QR token
- **When** its payload is examined and a bare user id is tried as a token
- **Then** the token carries no user identifier and the bare id is refused

### PLT-53-AC6: Role limits

- **Given** an operator session
- **When** they call admin, export, role or unrelated work endpoints
- **Then** 403; the permission set is minimal and cannot be widened by the user

### PLT-53-AC7: PIN policy (edge)

- **Given** a new PIN of 1234 or repeated digits
- **When** it is set
- **Then** refused; PIN attempts are rate limited per user and per device

### PLT-53-AC8: MFA exemption scope

- **Given** an operator user and an office user
- **When** each signs in
- **Then** the operator is not asked for MFA only via the badge path; the office user and any admin account always are, and the operator cannot use the exemption for password sign-in

### PLT-53-AC9: Camera unavailable or HTTP

- **Given** no camera or page not served over a secure connection
- **When** badge sign-in opens
- **Then** the typed badge code option is offered with the reason

### PLT-53-AC10: Other organization (negative)

- **Given** a badge of organization B
- **When** scanned at A
- **Then** refused with a generic 'not recognised' message and no data of B

## Out of scope here

Offline PIN verification (1b); Part 11 signing by operators; per-seat limits (none by P2).

## Open questions

- Can operators be exempt from MFA by policy for every customer? Reversible decision recorded; counsel and the customer confirm.
- Maximum badge lifetime and PIN length (4 to 6 digits per consult).

## Test notes

backend: PIN and token tests. api: lockout and role limits. e2e: badge flow on a phone-width viewport. ops-script: none.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence BadgeSignInTests.PLT53_AC1_GivenOperatorWithBadge_WhenScanAndPin_ThenSignedInWithInspectAndReportOnly
- AC2: evidence BadgeSignInTests.PLT53_AC2_GivenFiveWrongPins_WhenSubmitted_ThenLockedAuditedAndSupervisorNotified
- AC3: evidence BadgeSignInTests.PLT53_AC3_GivenIdleBadgeSession_WhenTouched_ThenPinRequiredAgain
- AC4: evidence BadgeSignInTests.PLT53_AC4_GivenRevokedBadge_WhenScanned_ThenRefusedAtOnce
- AC5: evidence BadgeSignInTests.PLT53_AC5_GivenBareUserId_WhenPresentedAsToken_ThenRefused; LabelAndBadgeRulesTests.PLT53_AC5_GivenNewBadgeCode_ThenOpaqueAndNormalizable; LabelAndBadgeRulesTests.PLT53_AC5_GivenNonBadgeText_ThenNotACode
- AC6: evidence BadgeSignInTests.PLT53_AC6_GivenOperatorSession_WhenCallingAdminExportRoleEndpoints_Then403
- AC7: evidence BadgeSignInTests.PLT53_AC7_GivenWeakPinOrIneligibleUser_WhenIssuing_ThenRefused
- AC8: evidence BadgeSignInTests.PLT53_AC8_GivenOperatorWithPassword_WhenPasswordSignIn_ThenMfaRequired
- AC9: evidence labels.spec.ts: 'typed badge code, then PIN: a wrong PIN shows the attempts; the right PIN signs in with inspect and report only'
- AC10: evidence BadgeSignInTests.PLT53_AC10_GivenOrgBBadge_WhenScannedAtA_ThenGenericRefusal
- Note: Physical-device badge scan and printer checks are a manual gate owed outside the run (docs/scanning-verification.md, D73).
