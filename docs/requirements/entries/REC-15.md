---
id: REC-15
title: "Two distinct components at a Part 11 style signing"
module: "Pack D Regulated electronic records (REC)"
priority: Must
phase: run15
slice: "F3"
round: "R2"
status: Resolved
source: "F3 file row REC-15 (S11 11.200(a)(1)); grounding G2 (REC-15); Addendum PD9, PD10"
tag: PARTIAL
decisions: ["PD9", "PD10", "D8", "D35"]
owner-overlap: "REC-16 (session rule), REC-18 (badge), REC-20 (reset leaves no factor), REC-33 (R3 counts wrong factors), REC-21 (person only)"
screens: ["pack records/:id signing dialog", "account/security"]
components: ["RecordSigningCore.VerifyAsync", "SignatureService.VerifyAsync", "ISignatureStepUp.HasAuthenticatorAppAsync", "RecordsSideEffects.AuditRequiredAsync"]
---

# REC-15 - Two distinct components

## Requirement

**Two distinct components.** A Part 11 style signing needs at least two distinct identification components: the signer's identification code (the user id, shown on the screen and not typeable by someone else) and a secret only the signer knows (the password), with an authenticator code as the second factor. A request with a correct password but a different user's session is refused; a request with the right user but a wrong password is refused and counted (REC-33, R3). Priority: Must (Pack-1). Source: 21 CFR 11.200(a)(1) as cited in the F3 file; WOM-51. Open question for counsel: is an authenticator app or passkey acceptable, and what about single sign-on (Q3).

## Grounding

Tag: PARTIAL. Re-verified on main 6bc2978c.

- Part 11 asks both components: `SignaturePolicy.Required` (`Modules.Work.Contracts/SignatureContracts.cs:81-85`); the ceremony maps to `credential_and_second_factor` (`Modules.Work/SignatureService.cs:231-248`); a wrong factor is audited and counted in an own unit (`:446-470`); TOTP replay refused (`Modules.Identity/SignInService.cs:279-297`).
- The user id component is the session owner: a session that is not the caller's is "sign in again" (`Modules.Retention/RecordSigning.cs:84-89`).
- SSO-only person: named refusal `signature_sso_password_unavailable` (`RecordSigning.cs:113-114`). A passkey-only person gets the generic `signature_factor_required` (no named reason): the gap.
- `ck_record_signature_part11_method_r3` allows only the two Part 11 methods at that level (M095, per grounding, not re-read).

## Design

- In `RecordSigningCore.VerifyAsync` (and `SignatureService.VerifyAsync` for the work order Part 11 path), after the SSO check and before the ceremony, when the requirement is both components: `ISignatureStepUp.HasAuthenticatorAppAsync(userId)` must be true, else 403 `signature_second_factor_unavailable` with text "Part 11 style signing needs an authenticator app. Add one under your account, or ask an administrator." Nothing is counted as a failed attempt; the refusal is audited `records.signature.refused` through `AuditRequiredAsync` (an audit failure is a 500, PD10).
- Pack-1 accepts the authenticator app only as the second component; passkey-only and SSO-only people cannot give a Part 11 signature (PD9). The product states no legal conclusion about passkeys.
- No change to the sealed signature CHECKs; no migration.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Platform lens (Priya Nair persona): a named reason beats a generic "factor required", and a wrong code must not look like an outage [SME]. Records lens (Walter Fontaine persona): two components are the floor; whether an app code counts as a "component" is counsel's call and the screen must not claim it [SME, Q3].

## Acceptance

### REC-15-AC1: right password, other person's session is refused
- **Given** organization Alpha (synthetic "Gulf Coast Fill and Pack"), site Mobile Plant, a Part 11 style slot on record R-100, Dana Ortiz signed in, and Marcus Lee's correct password
- **When** Dana's session posts a signing carrying Marcus Lee's password and a valid code of Marcus
- **Then** the request is refused (credential invalid or session not owner), no signature row exists, one refusal or failed-attempt row names Dana's id, and Marcus's counters are untouched

### REC-15-AC2: right user, wrong password is refused and counted
- **Given** Dana signed in with an authenticator app
- **When** she signs with a wrong password and a valid code
- **Then** 403 `credential_invalid`, nothing stored, one `workorders.signature.attempt_failed` row in its own unit naming user, record and time, and the count is visible to the R3 safeguard

### REC-15-AC3: passkey-only signer gets a named refusal (negative)
- **Given** Sam Reyes holds only a passkey (no authenticator app) and a role with `pack_records.sign`
- **When** Sam posts a Part 11 signing with the password and no code
- **Then** 403 `signature_second_factor_unavailable`, nothing stored, one `records.signature.refused` row with the code and actor kind, and no failed attempt is counted

### REC-15-AC4: a code used twice is refused (replay and concurrency)
- **Given** Dana's current authenticator code has just signed record R-100 slot 1
- **When** the same code is posted again for slot 2 within the same time step, and twenty parallel signings by two people hit one slot
- **Then** the second use is refused (no replay), exactly one signature row exists for the contested slot, and the loser gets 409 `already_signed` or `signature_slot_out_of_order`

### REC-15-AC5: tenant isolation with a control
- **Given** Alpha's record R-100 and Nadia Cole, signer in organization Bravo (synthetic "Harbor Dairy Labs")
- **When** Nadia posts a signing to R-100
- **Then** 404 with the unknown-id body, no row in either organization; control: Dana at Mobile Plant signs R-100, 200

## Resolution (Run 15 R2)
Resolved in the Run 15 R2 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R2 STOP IDLE); evidence: tests REC15_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
