---
id: REC-31
title: "Periodic check, recall or revision of credentials"
module: "Pack D Regulated electronic records (REC)"
priority: Must
phase: run15
slice: "F3"
round: "R3"
status: Resolved
source: "F3 file row REC-31; grounding G2 (REC-31); Addendum PD1, PD8, PD12; Run 9 AM-05, D39"
tag: PARTIAL
decisions: ["PD1", "PD12", "AM-05", "D39", "D8", "RD9"]
owner-overlap: "REC-32 (recall by request), REC-35 (periodic review mode), REC-20 (R2, controlled reset), REC-44 (credential_policy check), REC-04 (R1 pack gate)"
screens: ["settings/security", "auth/password-expired", "admin/credential-requests"]
components: ["CredentialState.BlockAsync", "SignInService.PasswordChangeRequiredAsync", "ISignatureStepUp.CredentialBlockAsync", "rule keys security.credential_review_periodic and password aging", "pack content identity.password_aging_default_days", "PasswordResetService.IssueForUserAsync", "credential_reset_request (kind password_recall)"]
---

# REC-31 - Periodic check, recall or revision of credentials

## Requirement

**Periodic check, recall or revision of credentials.** When the pack is on, password aging is on, with the interval set by the administrator (no number fixed by the product), a uniqueness history depth, and recall on events (suspected compromise, loss, reset). An expired password blocks sign-in until changed. A customer may instead choose an administrator-run periodic credential review (REC-35) if its counsel agrees; the choice is audited. Acceptance (F3): a password past its interval forces a change before the next signing; a recalled credential cannot be used. Priority: Must (Pack-1). Source: 21 CFR 11.300(b); PLT-13. Open question: Q7 (counsel).

## Grounding

Tag: PARTIAL. Source: G2 REC-31, re-verified on main 6bc2978c.

- Aging, history and expiry blocking are built: an aged password returns `password_expired` and a change ticket, no session (`Modules.Identity/SignInService.cs:116-124,197-202`); `ChangeExpiredPasswordAsync` asks the current second factor and ends sessions (:230-270); `PasswordAging.IsExpired` is `[RuleGoverned]` (:453-457). AM-05 moved aging to "active whenever a value is set"; the pack supplies a default only when unset (`Retention/PackContentMaterializer.cs:124,303`, per grounding).
- `must_change` is only ever set false (`PasswordReset.cs:111`, `SignInService.cs:261`, `UserAndRoleServices.cs:648`) and never read; `TenantImport` sets it true (`Tools/TenantImport.cs:296`).
- Aging bites only at sign-in; a session may run to `session.absolute_hours` (12 h) after the password aged.
- No `regulated_records` content file exists yet (R1 creates it); no periodic review alternative exists.

## Design

- Shared `CredentialState.BlockAsync(userId)` returns null, `must_change` or `expired`; with `security.credential_review_periodic` true aging is ignored. Sign-in uses it (outcome `password_expired`, existing ticket flow); the signing ceremony calls `ISignatureStepUp.CredentialBlockAsync` and refuses 403 `signature_credential_reset_pending`, audited, before the throttle check. `must_change` is enforced only while the pack is on (PD1).
- Pack data: `identity.password_aging_default_days` = 90, labelled unverified, written only when the tenant value is unset (Ruling for Scott; the product fixes no number in code).
- Recall on events is the `password_recall` request (REC-32): verifier replaced by a hash nobody knows, `must_change = true`, sessions ended, reset link emailed. Periodic mode and the intervals change through the existing rule-set draft and approval, which forces a second person; that approval is the audited choice.
- Counsel confirmation text for the periodic mode is a pack notice, not a statement of fact.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Security lens (Priya Nair persona): modern guidance drops forced aging, so aging here exists only because the source names it; offer the review alternative and keep the choice explicit [SME]. Records lens (Walter Fontaine persona): aging is simple and an inspector recognizes it, so the pack default is on when the pack is on [SME]. The 90-day value is a placeholder owned by the customer's counsel.

## Acceptance

### REC-31-AC1: a password past its interval forces a change before the next signing
- **Given** organization Alpha (Northfield Dairy, synthetic) with the pack on, `password_aging_days` 90, Dana Cole signed in 80 days after setting her password with a session open
- **When** day 91 passes while her session is still open and she opens a record and signs
- **Then** the signing is refused 403 `signature_credential_reset_pending` with a `records.signature.refused` row, nothing is signed; at her next sign-in she gets `password_expired`, changes the password with her current code, and can sign

### REC-31-AC2: recalled credential cannot be used
- **Given** Priya Raman and Walter Boyd are administrators of Alpha and Rosalie Vance holds a signing permission
- **When** Priya requests a `password_recall` for Rosalie, Walter approves, and Rosalie then tries her old password at sign-in and at a signing prompt on an open session
- **Then** her sessions are ended, the old password fails at both, a reset email is queued, `must_change` is true until she sets a new password through the link, and `identity.credential.recalled` is audited

### REC-31-AC3: must_change blocks sign-in and signing only with the pack on (negative control)
- **Given** an imported account with `must_change` true in Alpha with the pack on, and the same state in organization Charlie with the pack off
- **When** each person signs in
- **Then** Alpha's person is sent to the password change (`password_expired`) and cannot sign until done; Charlie's person signs in as today (no new refusal when the pack is off)

### REC-31-AC4: periodic mode and pack default honour the administrator's value
- **Given** `password_aging_days` already 120 in Alpha and the pack switched on twice
- **When** the pack's default 90 would apply, and later the rule `security.credential_review_periodic` is approved by a second administrator
- **Then** the stored 120 is kept (no overwrite), after approval aging stops blocking sign-in, and the approval and its approver are audited; the same approver as drafter is refused

### REC-31-AC5: tenant isolation and the race of change against signing
- **Given** Nadia Cole, administrator of organization Bravo, and Alpha's recalled user Rosalie; Dana changes her password while another device submits a signing
- **When** Nadia posts a recall for Rosalie's id, and the change and signing run 20 times in parallel
- **Then** Nadia gets 404 with no row written in either organization; each signing either completes on the still-valid credential or is refused `signature_credential_reset_pending`, never both outcomes for one attempt

## Resolution (Run 15 R3)
Resolved in the Run 15 R3 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R3 STOP IDLE); evidence: tests REC31_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
