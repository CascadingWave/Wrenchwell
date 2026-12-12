---
id: REC-16
title: "Continuous session rule for later signings"
module: "Pack D Regulated electronic records (REC)"
priority: Must
phase: run15
slice: "F3"
round: "R2"
status: Resolved
source: "F3 file row REC-16 (S11 11.200(a)(1)(i), (ii)); grounding G2 (REC-16); Addendum PD1, PD8"
tag: PARTIAL
decisions: ["PD1", "PD8", "D8", "D35", "RD3"]
owner-overlap: "REC-17 (strict option), REC-15 (components), REC-18 (shared device), REC-31 (R3 aged password at signing)"
screens: ["pack records/:id signing dialog", "pack settings (step-up)"]
components: ["RecordSigningCore.VerifyAsync", "StepUpSettingService (draft gate)", "SessionService", "SignatureStepUp.MarkFirstSignedAsync"]
---

# REC-16 - Continuous session rule

## Requirement

**Continuous session rule (amended by PD8).** One sign-in session is one continuous period of controlled system access. It ends at sign-out, at the idle timeout, at an administrator revoke and at the maximum session length. The FIRST signing in a session needs all components. A LATER signing in the same personal session needs all components by default; the one-component mode (the password again) applies only to a record type whose step-up setting an administrator drafted and a second administrator approved. A signing outside a continuous period needs all components. Counsel is to confirm what "continuous period" means (Q4). Priority: Must (Pack-1). Source: 11.200(a)(1)(i), (ii); WOM-51; MOB-18; PLT-19.

## Grounding

Tag: PARTIAL (rule built, default strict per D8).

- `RecordSigningCore.VerifyAsync` (`Modules.Retention/RecordSigning.cs:96-117`): Part 11 needs both unless the personal session already signed with both (`FirstTwoFactorSignedAt`) AND the type's approved mode is `session_relaxed`; then the password again, method `credential_in_session`. Shared devices never relax.
- `StepUpSettingService` (`RecordSigning.cs:909-1000`): draft, second-administrator approval, withdraw with reason; no approved row = strict (`ModeAsync` `:917-920`).
- First-signing stamps are set once (`SignatureStepUp.MarkFirstSignedAsync`, `Modules.Identity/SignatureStepUp.cs:75-84`, per grounding, not re-read). Idle and absolute expiry in `SessionService.ValidateAsync` (`Modules.Identity/MfaAndSessions.cs:208-235`).
- F3's default (session rule) conflicts with D8; the code follows D8 and so does PD8. A new sign-in always issues a new session with null stamps (new period by construction).

## Design

- No change to the signing rule. The wording above replaces the F3 acceptance 2 ("password or passkey assertion"): the later component is the password; a passkey assertion is not built (PD9).
- `StepUpSettingService.DraftAsync` requires the `regulated_records` pack to be switched on for the organization (`PackSwitchService.IsActiveAsync(code, null)`, `Modules.Config/PackSwitchService.cs:284`), else 409 `pack_not_active` (PD1). Approve and withdraw are unchanged; an approved row in force keeps working if the pack is later off.
- Not built: explicit end of an old session when another person signs in on the same browser (needs a cookie read and a CHECK widening; the new sign-in already starts a new period). Several tabs share one session; "continuous" equals the session (Q4 stays open).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Field lens (Rosalie Thibodeaux persona): twelve inspections in a row means eleven fast signings only where the customer approved the relaxed type, and a short idle timeout sends her back to the full ceremony; say so on the settings screen [SME]. Records lens (Walter Fontaine persona): strict by default for safety-critical types; the relaxed mode is an explicit, audited choice [SME].

## Acceptance

### REC-16-AC1: relaxed type, four cases
- **Given** record type `calibration_review` (synthetic) with an approved `session_relaxed` row in force at Mobile Plant, Dana Ortiz with an authenticator app
- **When** Dana signs record A (password and code), signs record B ten minutes later in the same session (password only), waits past `session.idle_minutes` and signs record C, then signs out, signs in and signs record D
- **Then** A asks both, B accepts the password again (method `credential_in_session`), C asks both, D asks both; each case is a test

### REC-16-AC2: strict default and the ending events (negative)
- **Given** a type with no approved row, a relaxed type whose session was revoked by an administrator, and a session past `session.absolute_hours`
- **When** Dana signs a second record in each case
- **Then** every case asks both components; the revoked and expired sessions answer "sign in again"; no signature is stored on the password alone

### REC-16-AC3: the setting needs the pack and a second administrator
- **Given** organization Alpha with the pack off, then on, and administrators Imani Okafor and Lee Park
- **When** Imani drafts `session_relaxed` for a type with the pack off, again with the pack on, and then tries to approve her own draft
- **Then** the first draft is 409 `pack_not_active`, the second succeeds, the self-approval is refused (the drafter cannot approve), Lee approves, and `records.stepupsetting.*` rows are written

### REC-16-AC4: concurrent first signings stamp once (concurrency)
- **Given** a fresh session of Dana and two records
- **When** two signings of different records run at the same instant in her session
- **Then** the first-signed stamp is set once (one conditional update), neither signing is silently downgraded, and each stored signature names its auth method

### REC-16-AC5: tenant isolation with a control
- **Given** Alpha's approved relaxed row and Bravo's administrator Nadia Cole
- **When** Nadia lists and approves step-up settings and a Bravo Part 11 record is signed twice in one session
- **Then** Nadia sees no Alpha row (the unknown 404 on an Alpha id), Bravo's own type is strict, the second Bravo signing asks both; control: Alpha's Dana gets the relaxed mode

## Resolution (Run 15 R2)
Resolved in the Run 15 R2 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R2 STOP IDLE); evidence: tests REC16_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
