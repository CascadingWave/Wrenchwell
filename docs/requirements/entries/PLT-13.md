---
id: PLT-13
title: "Local accounts with MFA, password policy and lockout"
module: PLT
priority: Must
phase: 1a
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["DH3", "D12", "A10"]
owner-overlap: "Owner of credentials; WOM-51 signatures reference it; MOB-18."
screens: ["scr-plt-orgsettings-detail", "scr-idn-signin", "scr-idn-password-reset", "scr-idn-invitation-accept", "scr-idn-mfa-enrol", "scr-idn-account"]
components: []
---

# PLT-13 - Local accounts with MFA, password policy and lockout

## Requirement

Verbatim from the Module H table (priority column: Must (1a); source: CMP stated; REG 21 CFR 11.300; SME:PN, WF; open question: none):

> **Local accounts with multi-factor authentication** (authenticator app or passkey); password policy with uniqueness and aging; failed-login lockout with alert

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair: TOTP window of one step only, clear message on clock skew; recovery codes single-use and hashed; MFA reset is an audited action by a different admin; lockout progressive and temporary, must not let an attacker lock the last admin; break-glass is audited [V Consult_Priya_Nair s2, s6 items 6-8].
- Walter Fontaine: password aging and re-authentication belong to the regulated pack (D12); I read 21 CFR 11.10 and 11.50/11.70 in the mapping; 11.100 to 11.300 sections are NOT collected there, so no Part 11 claim is made for credentials [V 21cfr11-electronic-records-requirement-mapping s3].
- Rosalie Thibodeaux: operator/driver role is the exempt exception (PLT-53); everyone else needs MFA [V Consult_Rosalie s4].
- Deferral: passkey (WebAuthn) is Should-follow behind the same interface; the authenticator app is the committed method [V TraceabilityMatrix PLT-13].

## Acceptance

### PLT-13-AC1: TOTP enrolment and recovery codes

- **Given** a new user with a valid invitation
- **When** they enrol an authenticator and enter a valid code
- **Then** the factor becomes active, a batch of single-use recovery codes is shown once and cannot be shown again, and they are stored hashed

### PLT-13-AC2: Clock skew

- **Given** TOTP enabled and the device clock 2 minutes off the server
- **When** the user enters the code shown
- **Then** sign-in fails with a clear message mentioning the clock and only the one-step window is accepted; a code within the window succeeds

### PLT-13-AC3: Recovery code is single use

- **Given** a user who lost the device
- **When** they sign in with a recovery code and later reuse the same code
- **Then** the first use works and is logged; the reuse is refused

### PLT-13-AC4: Lockout is progressive and not bypassed

- **Given** N consecutive failed password attempts (N is the configured threshold)
- **When** the correct password is then given during the lockout
- **Then** it is still refused with the end time stated, an administrator alert is raised, the lock expires, and the failed attempts are audited without account enumeration in the message

### PLT-13-AC5: Last active administrator never permanently locked

- **Given** the only active administrator is locked by failed attempts
- **When** the documented break-glass local recovery is used
- **Then** access is restored, the break-glass use is audited, and a second administrator is required to reset another admin's MFA

### PLT-13-AC6: Password policy

- **Given** the policy with length, uniqueness depth and the offline common-password list
- **When** a user sets a breached or recently used password
- **Then** it is rejected with no network call (PLT-04); aging applies only if the Regulated records pack is on

### PLT-13-AC7: Cannot remove only second factor

- **Given** a user with one active factor
- **When** they try to remove it
- **Then** removal is blocked

### PLT-13-AC8: Passkey (deferred)

- **Given** the build without WebAuthn
- **When** the sign-in screen is inspected
- **Then** no passkey control is shown; if built, it follows the same MFA rules and the test is added

## Out of scope here

SAML and passkey unless built; Part 11 signing re-authentication levels (WOM-51, S2); SMS second factor (no SMS in version one).

## Open questions

- Lockout threshold and durations (defaults) are not given in the BR; the specification says progressive and temporary only.
- Password aging default period when the Regulated pack is on.

## Test notes

backend: TOTP skew, lockout, policy unit tests. api: sign-in flows and generic error text. e2e: enrolment and sign-in. ops-script: break-glass procedure walk.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence R6dIdentityGapTests.PLT13_AC1_GivenNewUser_WhenEnrollingAuthenticator_ThenFactorActiveAndRecoveryCodesShownOnceAndStoredHashed
- AC2: evidence R6dIdentityGapTests.PLT13_AC2_GivenCodeTwoMinutesOff_WhenEnrollingAndSigningIn_ThenRefusedWithClockMessageAndOneStepWindowAccepted; deviation (D77) - the sign-in code refusal stays generic while the sign-in screen text names the device clock; follow-on: none planned; decision D77
- AC3: evidence R6dIdentityGapTests.PLT13_AC3_GivenRecoveryCode_WhenUsedTwice_ThenFirstWorksAndIsLoggedAndReuseRefused
- AC4: evidence CarryOverR4Tests.PLT13_AC4_GivenRepeatedFailures_WhenAccountLocks_ThenAdministratorsAlerted
- AC5: evidence CarryOverR4Tests.PLT13_AC5_GivenLockedAdministrator_WhenBreakGlassUnlock_ThenAccessRestoredAndAudited
- AC6: evidence R6dIdentityGapTests.PLT13_AC6_GivenPasswordPolicy_WhenSettingCommonOrRecentlyUsedPassword_ThenRejected
- AC7: evidence R6dIdentityGapTests.PLT13_AC7_GivenOneActiveFactor_WhenRemovingIt_ThenBlocked
- AC8: deviation (D77) - passkeys are deferred by the scenario's own text and not built in S1; follow-on: later slice; decision D77
- Note: AC4: the locked sign-in answer states the end time as the scenario requires; that it reveals the account exists is logged as a Tier 2 candidate for the Orchestrator (D84 list).

## Run 9 amendment (AM-05)

Amended text (AM-05, Run 9; docs/requirements/run9-amendment-log.md): "Password aging is available to every tenant; on by default only when the Regulated records pack is on; a periodic credential review may replace it if counsel agrees. A user record can carry an identity verification (method, verified by, date) that a pack can require before signing, and an administrator can name a security contact role that receives lockout, repeated-failure and unauthorized-use alerts (PEN-23)."

Amended by AM-05 (Run 9); identity attestation and security contact built by PEN-23. Correction of the PLT-12 AC4 attribution: the pack gate on password aging was documented as PLT-12 AC4 (scenario AC4 above says "aging applies only if the Regulated records pack is on"). Under AM-05 aging applies whenever an administrator sets a period, pack on or off; the Regulated records pack supplies a default only when the value is unset. The PLT-12 AC4 tests were amended to this rule as a disclosed test amendment (register K524), not loosened silently. The original text above is kept as history.
