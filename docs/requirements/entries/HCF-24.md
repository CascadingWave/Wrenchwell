---
id: HCF-24
title: "Restoration sign-off: a different qualified person; on-call remote path"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Must
phase: run13b
slice: "F6"
round: "R2"
status: Resolved
source: "F6 file row HCF-24 (H-C); grounding G3 (HCF-24); Addendum HR12"
tag: PARTIAL
decisions: ["HR12", "HR28", "RS (repairer never signs, remote path recorded)", "D2a", "D6", "PD3", "PLT-17"]
owner-overlap: "HCF-22 (closing over limit), HCF-25 (restoration instant and elapsed), HCF-16 (R1: the linked test record), HCF-49 (R3: rules cannot sign), HCF-42 (R4: addenda only), HCF-51 (R3: pending signature blocks switch-off)"
screens: ["healthcare/impairments/:id (restoration, sign-off)", "healthcare/impairments/awaiting-signoff"]
components: ["entry kind restoration", "POST /healthcare/impairments/{id}/restoration", "signature_slot_rules slot 1 (excluded_sets repairer, allow_override false)", "SeparationSets.Repairer and ExcludedAsync case (M271)", "POST /healthcare/impairments/{id}/sign-remote", "final-sign hook (derived fields, status closed, ends plan)", "permission healthcare.sign and healthcare.verify_remote"]
---

# HCF-24 - Restoration sign-off

## Requirement

**Restoration sign-off.** The impairment ends only with a restoration entry: end time (occurred-at, late-entry flag and reason), the test or check that showed the system is back (a linked inspection record, HCF-16), and a sign-off by a permitted role who is not the person who did the repair, per D2a and PD3 (on-call supervisor may sign remotely on a one-person shift). Rules and automation cannot end an impairment. Closed impairments take addenda only. Acceptance (F6): given the technician who restored the system tries to sign the restoration, when submitted, then it is refused unless the one-person-shift remote path is used and recorded (build ruling HR12: the repairer is refused on every path; the remote path is a different on-call person). Priority: Must (Pack-1). Source: 482.41(b)(8) ("until the system is back in service"); WOM-28, WOM-29, PLT-17; DI2. Open question: who may declare a system back in service at a customer (the licensee names the sign role).

## Grounding

Tag: PARTIAL. REUSE signature slots with separation sets as data, qualification warn, work order remote verification pattern. NET-NEW one separation set and a record-level remote path.

- `signature_slot_rules {record_type, slot_no, meaning, signer_role, required, signer_mode, excluded_sets, allow_override, allow_after_lock}` (`Packs.Content/safety/safety_energy_control.pack.json:1155-1159`). Signing locks the row, checks order, signer, attestation and separation (`Retention/RecordSigning.cs:159-170`); `ExcludedAsync` has four cases (`:509-538`); the set list is closed (`Retention.Contracts/SigningContracts.cs:99-102`); refusal 403 `separation_of_duties`, no override when `allow_override` is false (`RecordSigning.cs:379-386`). The `excluded_sets` CHECK lists the sets (`M123_InspectionAssigneeCreatorSet.sql:37-38`), so a new set needs a migration.
- Repairer from the work order: `orders.DoersAsync` (`Work/WorkOrderDefectOrders.cs:53`), used by Fleet certification and the return gate.
- Qualification check at signing warns, never blocks (`RecordSigning.cs:362-363`; D6).
- PD3 exists for work orders: `VerifyRemoteAsync` (`Work/CloseoutService.cs:558-608`): verb `verify_remote` (`Access.Contracts/AccessContracts.cs:25`), method list, mandatory reason, time between completion and now, refused 409 when another eligible verifier exists (`:594`). No record-level equivalent.
- Linked test record: link kinds `inspection` and `pack_record` (`M113:29`); `sign_preconditions` at the final signature (`RecordSigning.cs:337-346,359`).

## Design

- Entry kind `restoration` (`POST /api/v1/healthcare/impairments/{id}/restoration`, `healthcare.create`): occurred-at is the restored-at (not before `start_at`; future tolerance 5 minutes; beyond the late margin needs `late_reason`). The hook sets status `restored` ("restored, awaiting sign-off"), stops the clock satisfied at the entered instant, ends the fire watch plan, writes the elapsed calc run and the derived fields (HCF-25).
- Preconditions of the sign: status `restored`; a link of role `restoration_test` to an inspection or pack record that is closed; otherwise 422 listing what is missing.
- Slot 1 `restoration_verified`, `signer_role verifier`, `excluded_sets ["repairer"]`, `allow_override false`. New separation set `repairer` = doers of the linked and prompt-source work orders PLUS the user who recorded the restoration entry. `record_creator` is not excluded (a life-safety officer may open and sign).
- Remote on-call: `POST /api/v1/healthcare/impairments/{id}/sign-remote` (`healthcare.verify_remote`): method (existing list), mandatory reason, `at` between the restoration entry and now; refused 409 `verifier_available` when another active `healthcare.sign` holder at the site, not in `repairer`, exists; refused 403 `separation_of_duties` for anyone in `repairer`. Stored: `verification_mode remote_on_call`, method, reason. Not an override of separation.
- A missing qualification warns and never blocks (D6). Delegation cannot cover self-certification (PLT-17).
- Final-sign hook: status `closed`, final derived fields from stored instants, plan ended. Closed takes addenda only.
- Refusals are audited in their own unit of work (`healthcare.impairment.sign_refused`). Rules and AI cannot sign (regulated actor guard; HCF-49 test in R3).

## SME lens notes

AI persona lenses, not experts. Life-safety lens: "who is allowed to declare a sprinkler system back in service" is the customer's rule; the product only enforces "not the person who did the repair" [SME]. Planner lens: a one-person shift is real; the on-call supervisor path must be recorded with method and reason, and must be unavailable when a second signer is on site [SME, PD3]. Open for a practitioner: the F6 wording and HR12 differ for a one-person shift (spec D2).

## Acceptance

### HCF-24-AC1: the repairer cannot sign, on any path
- **Given** a restored record (restored at 2027-06-15 17:40) with a linked closed test record, work order WO-5521 done by Dana Ortiz, and Dana holding `healthcare.sign` and `healthcare.verify_remote` by an assignment error
- **When** Dana submits the slot signature, then submits the remote sign with method "phone" and a reason
- **Then** both are refused 403 `separation_of_duties`, `healthcare.impairment.sign_refused` is audited in its own unit, the record stays `restored`, and no signature row exists

### HCF-24-AC2: a different qualified person signs; the record closes
- **Given** the same record and Ravi Menon (`healthcare.sign`, not a doer of WO-5521)
- **When** Ravi signs slot 1 with his attestation at 18:05
- **Then** the signature is stored, status becomes `closed`, `restored_at` 17:40 and the elapsed seconds are derived from the stored instants, `healthcare.impairment.restoration_signed` (mode `slot`) is audited, and the record now takes addenda only

### HCF-24-AC3: one-person shift: on-call supervisor signs remotely, recorded
- **Given** a restored record, Dana as the only person on site, Priya Shah (`healthcare.verify_remote`, on call) and no other `healthcare.sign` holder at the site
- **When** Priya signs remotely with method "video", reason "Only technician on site; verified by video of the flow switch test" and `at` 18:10
- **Then** the record closes, the verification mode `remote_on_call`, method and reason are stored, the audit names Priya and the mode, and the same call is refused 409 `verifier_available` when Ravi (`healthcare.sign`, at the site) exists

### HCF-24-AC4: preconditions: no linked test, or not restored (negative)
- **Given** a restored record with no `restoration_test` link, and an open record with no restoration entry
- **When** Ravi signs each
- **Then** both are refused 422 naming what is missing (the linked test record, or the restoration entry), nothing is written, and a restoration `at` before `start_at` is refused 422

### HCF-24-AC5: replay, concurrency, rules, isolation
- **Given** two signers (Ravi and Tom Becker) at the same instant, an automation rule, and Nadia Cole of Bravo
- **When** both sign at once, the rule tries to sign and to record a restoration, and Nadia reads and signs the Alpha record
- **Then** one signature wins and the other gets 409 `slot_signed`, the rule is refused (403, audited with actor type), Nadia gets 404 with the same body for read and sign; control: Ravi reads the record, 200

## Build notes (Run 13b R2)

Resolved in round R2 (commits 95521796 red-first tests, 8bdbb7ac code, and the R2 close commit with the QA-R2 defect fixes D1 to D7 and M260); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR2*Tests.cs, Tests.Structural/Run13bRoundR2Tests.cs and Tests.Unit ImpairmentElapsedMathTests. Forks F1525 to F1548 in the run status file.
