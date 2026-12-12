---
id: PEN-26
title: "Separation of duties as a rule (signer must not be in set X; recorded override)"
module: "Pack enablement (PEN, Module K)"
priority: Must
phase: run9
slice: "K"
round: "R3"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-K-pack-enablement.md PEN-26 (CG-20; F1 G5, F4 FG9; SAF-27; FLT-29; HCF-24; REC-22); grounding K3.md PEN-26"
tag: PARTIAL
decisions: ["Addendum D11", "Addendum D1", "Addendum D28", "Run 3 WOM-29 D10"]
owner-overlap: "WOM-29 (verifier case, stays hard-coded), PEN-20 (slots, same table), PEN-24, PEN-25, PO and PM approval checks (stay hard-coded), Notifications"
screens: ["scr-sig-slots (the read-only slot list shows the exclusion sets)"]
components: ["SeparationRules.Evaluate (pure)", "signature_slot_rule (exclusion columns)", "procedure_authorization", "SigningCore (separation step)", "notification type signature.sod_override"]
---

# PEN-26 - Separation of duties as a rule

## Requirement

Full source text: "**Separation of duties as a rule.** A signature slot or sign-off step can say "the signer must not be in set X", where X is defined as data: the performer, earlier signers, users of a procedure (by assignment or authorization), the verifier. A blocked signer sees the reason. A setting per slot allows a recorded override with supervisor notice. WOM-29 stays as the verifier case. **Acceptance:** a user listed as authorized on a procedure cannot sign its periodic inspection"

Priority: Must (Run 2). Open question in source: F1 disagreement 1 (already ruled for the verifier case by WOM-29 D10; not reopened).

## Grounding

Tag: PARTIAL. REUSE (hard-coded, stays): WOM-29, purchasing, receiving, inspection, PM and approval separation checks. NET-NEW: the data-defined sets per slot, the procedure authorization data, the earlier-signers set at signing, the per-slot recorded override with notice.

Evidence:
- WOM-29: `SeparationOfDuties.Check` and `DoerSet` (`CloseoutContracts.cs:42-100`): refuses completer, time-entry users, step-result users, assignees, starter and delegates; creator exception from rule `closeout.verifier_may_be_creator` (`CloseoutContracts.cs:253`, seeded false at `system-seed.json:556`); code `wo_separation_of_duties`; called at `CloseoutService.cs:613-660`, refusal audited `verification_refused`; the reason text never names another person (`CloseoutContracts.cs:50-52`).
- Purchasing `RequisitionApprovals.DecisionAsync` (`:126-139`, reasons `requester_cannot_approve`, `editor_cannot_approve`), receiving `ReceivingService.cs:465`, inspections `ins_separation_of_duties` (`InspectionService.cs:378`, `:516`), PM `pm_separation_of_duties` (`PmScheduleService.cs:184-189`), `approve_own_order` (`WorkOrderApprovals.cs:54`), config `IApprovalPolicy.EnsureSeparateApprover` (`ConfigContracts.cs:33-44`).
- Override notice pattern: `SafetyNoticeTypes.GateOverride = "work_order_gate_override"` (`StartGateContracts.cs:117`), audit `workorders.workorder.gate_overridden`.
- Not found by `signer_not_in`, `excluded_signers`, `SignerExclusion`; no procedure authorization model (`loto` is only a safety item kind pinning a document revision, `M037:295`, `:23`).

SAF findings for this row:
- SAF-26a: WOM-29's `DoerSet` already includes assignees and the starter, so K's list overlaps and partly widens it; the hard-coded check stays and is not re-expressed.
- SAF-26b: K cites "F1 disagreement 1"; WOM-29 already ruled D10 (creator excluded unless the setting is on). Not reopened.
- SAF-26c: the acceptance (a user authorized on a procedure cannot sign its periodic inspection) needs procedure authorization data, which the core does not hold; it is supplied by the F1 pack through the new table.

## Design

Data (new migration, number assigned at build; additive):
- `app.signature_slot_rule` (created in PEN-20) carries the exclusions: `excluded_sets text[]` with CHECK that every element is one of `performer`, `earlier_signer`, `procedure_user`, `verifier`; `procedure_ref_field text NULL` (name of the pack record field that holds the procedure reference, required when `procedure_user` is used); `allow_override boolean NOT NULL DEFAULT false`; `override_notice_role_id uuid NULL` (the supervisor role to notify).
- `app.procedure_authorization`: `org_id`, `id`, `procedure_ref text` (the reference the pack uses, for example a document number), `user_id` (composite FK `app.app_user`), `basis text CHECK IN ('assigned','authorized')`, `effective_from date`, `effective_to date NULL`, audit columns. FORCE RLS, no DELETE (end by `effective_to`), frozen except `effective_to`. Reference data supplied by the pack or an administrator; record type `procedure_authorization` is not needed (table exemption "reference data" with the audit event below).
- Sets, evaluated at signing from committed data: `performer` = the record's creator and every signer of a slot with role `completer` on the same record; `earlier_signer` = signers of slots with a lower number; `verifier` = signers and assignees of slots with role `verifier` on the record; `procedure_user` = users with a `procedure_authorization` row in force on the signing date for the record's procedure reference.
- `SeparationRules.Evaluate(rule, facts)` is a pure function modelled on `SeparationOfDuties.Check` and returns allowed, or blocked with a reason code (`performer`, `earlier_signer`, `procedure_user`, `verifier`) and a fixed text that never names another person. `SigningCore` calls it after the slot-order check and before the credentials. WOM-29 stays in `CloseoutService`; no slot rule rows exist for the work order record type, so work order closeout behaviour is unchanged (regression test).
- Override (RS): when the slot has `allow_override = true` the blocked signer may resubmit with `overrideReason` (at least 10 characters); the signing proceeds, `record_signature.override_reason` and `override_exclusions` are stored, a `records.separation.overridden` audit row is written, and one notice `signature.sod_override` (new notification type and template in system seed) goes to the holders of `override_notice_role_id` at the record's site, falling back to administrators, once per record, slot and person. When `allow_override = false` (the default) the reason is ignored and the refusal stands (403 `signature_override_not_allowed`).
- Endpoints: no new route; refusals come from `POST /records/{recordId}/signatures` (`records.sign`); `GET /records/{recordId}/signature-slots` (`records.view`) shows each slot's state with the reason for the caller. `POST /procedure-authorizations` and `POST /procedure-authorizations/{id}/end` (`records.administer`), `GET /procedure-authorizations?procedureRef=` (`records.view`).
- Audit events: `records.signature.refused` (reason code), `records.separation.overridden`, `records.procedureauthorization.recorded`, `records.procedureauthorization.ended`. RS: signatures, roles, audit. The hard-coded WOM-29, purchasing, PM and approval checks are untouched.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: the person who wrote the procedure or is trained on it is the last person who should be the independent check on it; the set must be data so a pack can say so [INF].
- Rosalie Thibodeaux [SME]: a hard block with no override strands a shift on a small crew, and then people share logins; a recorded override with a notice is the safer valve [INF].

## Acceptance

### PEN-26-AC1: an authorized user cannot sign the periodic inspection
- **Given** record type `test_pack.periodic_inspection` with slot 1 (completer, no exclusions) and slot 2 Inspector (`excluded_sets = [procedure_user, performer]`, `procedure_ref_field = procedure_ref`), a record with `procedure_ref = "SOP-114"`, and Sam Ortega authorized on "SOP-114" from 2026-01-01
- **When** Sam, who is not the performer, signs slot 2 on 2026-11-16 at 10:20 America/Chicago
- **Then** 403 `signature_separation_of_duties` with a fixed reason ("You are authorized on this procedure and cannot sign this inspection."), nothing stored, `records.signature.refused` with reason `procedure_user`; Eli Marsh, not authorized, signs slot 2 successfully

### PEN-26-AC2: performer and earlier signers are blocked as data says
- **Given** slot 3 with `excluded_sets = [earlier_signer]` and Dana who signed slot 1
- **When** Dana tries slot 3, and Dana tries slot 2 whose set is `[performer]` after she signed a completer slot
- **Then** both are refused with the matching reason code, a user in neither set signs, and a slot with an empty set allows Dana

### PEN-26-AC3: override only where the slot allows it, with notice and audit
- **Given** slot 4 with `allow_override = true` and `override_notice_role_id = Supervisor`, slot 5 with `allow_override = false`, and Sam blocked on both
- **When** Sam resubmits both with `overrideReason = "Only qualified inspector on shift"`
- **Then** slot 4 is signed with the reason stored, `records.separation.overridden` written and one notice sent to the supervisor (not repeated by a second attempt); slot 5 stays refused 403 `signature_override_not_allowed`; a reason shorter than 10 characters is 422 `signature_override_reason_required`

### PEN-26-AC4: WOM-29 is unchanged
- **Given** the Run 3 WOM-29 tests and a work order whose completer tries to verify
- **When** the closeout verification runs
- **Then** the result is the same `wo_separation_of_duties` refusal as before and no slot rule row is read

### PEN-26-AC5: tenant isolation with a negative control
- **Given** procedure authorizations and slot rules of organization A, and a user of organization B who is authorized on "SOP-114" in B only
- **When** B signs a record of B referencing "SOP-114", and tries to read or end A's authorization id
- **Then** B's rule uses only B's authorizations, A's ids answer 404, and A's authorizations never block B's users (negative control: Sam in A is still blocked)

### PEN-26-AC6: concurrency and idempotency of the override notice
- **Given** two parallel override submissions by Sam for slot 4 and a replay of one of them
- **When** they are submitted together
- **Then** one signature is stored (the other is 409 `signature_already_signed`), exactly one notice is sent, and the replay returns the stored signature

## Out of scope here

Re-expressing WOM-29, purchasing, PM or approval checks as data (D11 keeps them hard-coded). Authoring procedures or training records.

## Open questions

- None; D11 settles the form.

## Resolution (Run 9 R3)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 586a0d9 (QA, before the code; K524 amendment) and 66849da (slot view); code eddc744 (M095 and the R3 services), 317c26b (test repairs, K604), 66849da (screens, K616, K617), ebc8a6c (slot view, pack-record signing policy), the spec-fix commit after it (K618).
- Suites: unit 2211/2211; structural full 1312/1312; integration Run9 602/602, signature/closeout/addenda/verification/records/notification 432/433 (the red is the pre-existing time-of-day dependent Run 7 test CO_R7_3_AC2, finding R9-F10), identity/session/federation/isolation/grants/provisioning 1676/1677 (R9-F1); frontend unit 1895/1895; E2E run9-r3 3/3 three times (first pass 2/3 on a spec defect), run9-r2 4/4, run9-r1 3/3, config-r3 3/3, route sweep 2/2, sign and closeout chains 16/16; 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Signature and identity behaviour is RS for Scott (Gate 5). The orchestrator closes after merge.
