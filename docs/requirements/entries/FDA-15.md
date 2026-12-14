---
id: FDA-15
title: "Release verification by a second person (setting, default off)"
module: "Pack D Food (FDA)"
priority: Should
phase: run15
slice: "F2"
round: "R6"
status: Resolved
source: "F2 file row FDA-15 (F2.3); grounding G4 (FDA-15); Addendum PD23"
tag: PARTIAL
decisions: ["PD23", "D2a", "D5", "WOM-28", "WOM-29"]
owner-overlap: "FDA-13, FDA-14 (the release gate), FDA-05 (the flag), FDA-54 report 6 (verification state column)"
screens: ["food/settings (release verification)", "work-orders/:id (closeout and verify)"]
components: ["pack_settings food.release_verification_required (protected)", "flag class_config_fallback.release_verification", "CloseoutService.FactsAsync (one more input)", "VerificationRules.Reason overload"]
---

# FDA-15 - Release verification by a second person

## Requirement

Per asset class, the customer may require that the person who confirms release is not the person who did the work (WOM-28 verification, optional per type). Default is off. A planned verifier is a role queue, never auto-assigned (D5). Acceptance (F2): with the setting on, the performer cannot verify; with a one-person shift, the fallback is a recorded reason and a notice to a supervisor, not a silent bypass. Priority: Should (Pack-1). Source: WOM-28, WOM-29 pattern; D2a; D5. Open question: fallback on a one-person shift (remote verification or reason only).

## Grounding

Tag: PARTIAL. Source: G4 FDA-15, re-verified.

- Separation of duties is built: the completer, time-entry and step-result users, assignees and the starter can never verify (`Work.Contracts/CloseoutContracts.cs:55-95`, code `wo_separation_of_duties`). The one-person fallbacks exist: `remote_on_call` and low-risk `self_certify` with a stored reason.
- The verification mode has no class or flag input (`CloseoutContracts.cs:23-29`); the order's facts are computed in `CloseoutService.FactsAsync` (`Work/CloseoutService.cs:85-106`). F2 "per asset class" has no switch to turn on.
- A supervisor notice at self-certify was not found in `CloseoutService.cs:248-310`.

## Design

- The food-contact-surface flag item carries `class_config_fallback.release_verification {setting_key: "food.release_verification_required"}` (R6 content on R5's flag). `FactsAsync` computes `typeVerification` as today OR a flag input: for each asset of the order, `ClassConfigFallback.BlockAsync(db, assetId, "release_verification")`; the pack of the flag comes from the flag definition's `PackId` (no pack literal in core); `PackSettingReads.ResolveAsync` reads the setting for the order's site today; a true value makes the mode `separate_verifier` with the reason "The food-contact release setting requires a second person."
- The setting `food.release_verification_required` is boolean, default false, protected (a second administrator approves a change). Default off.
- Per type remains available through the work order type's own `verification_required` (existing screen).
- One-person shift: the existing `remote_on_call` path with its reason and the existing low-risk `self_certify`. The F2 supervisor notice is not found on disk; the Developer checks and logs a gap if none exists; no new notice type is invented here.
- A rule, import, AI or sync actor cannot verify (existing guards).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Safety lens (Walter Fontaine persona): wants this as the default on food-contact surfaces [SME]. Floor lens (Rosalie Thibodeaux persona): on a one-person night shift this stalls the line, so the fallback must be a reason, not a block [SME]. Working default stays off; the choice is a ruling for Owner.

## Acceptance

### FDA-15-AC1: the setting on makes the performer unable to verify
- **Given** Alpha (Bayou Foods, synthetic), Plant 1, the setting true at Plant 1 (approved by a second administrator), WO-2051 on FILL-04 completed by Dana Ortiz, and Tomas Reyes (technician, did not work on the order)
- **When** Dana tries to verify, then Tomas verifies
- **Then** the order's mode is `separate_verifier` with the reason shown, Dana is refused 409 `wo_separation_of_duties`, Tomas verifies and the order closes

### FDA-15-AC2: default off, and a non-person cannot verify (negative)
- **Given** Plant 2 where the setting was never changed, WO-2061 on a flagged asset at Plant 2, and an automation rule and an API key acting for Alpha
- **When** the order is completed, and the rule and the API key each try to verify WO-2051
- **Then** the mode at Plant 2 is `none` (no verification asked), both non-person attempts are refused with the audited regulated refusal and nothing changes

### FDA-15-AC3: tenant isolation with a control
- **Given** Alpha's setting true, Nadia Cole (administrator of Bravo, same flag code in her own org) and Ravi Menon (Alpha, Plant 2 only)
- **When** Nadia completes a Bravo order on a flagged Bravo asset, and Ravi reads WO-2051's verification state
- **Then** Bravo's order is not affected by Alpha's setting (mode `none`), Ravi gets 404 on the Plant 1 order; control: Lena Hart (Plant 1) reads the state, 200

## Resolution (Run 15 R6)
Resolved in the Run 15 R6 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R6 STOP IDLE); evidence: tests FDA15_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
