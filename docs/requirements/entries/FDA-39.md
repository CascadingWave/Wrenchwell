---
id: FDA-39
title: "Corrective action record"
module: "Pack D Food (FDA)"
priority: Must
phase: run15
slice: "F2"
round: "R7"
status: Resolved
source: "F2 file row FDA-39 (REG 117.150(a)(2)(i)-(iv), 117.150(d), 117.190(a)(3), 117.155(a)(3); WOM-30; DI2; SME:WF, AR; core gap CG1); grounding G5 (FDA-39); Addendum PD28"
tag: REUSE
decisions: ["PD28", "PD21", "PD22", "PD1", "DI2", "DI6", "D10a"]
owner-overlap: "FDA-40 (correction and reclassify), FDA-41 (draft from source), FDA-42 (closure), FDA-36 (review), FDA-28 and FDA-29 (R6, out of tolerance and impact list), FDA-52 (R8, packet section), FDA-56 (R8, automation limits)"
screens: ["pack-records/new?type=fda_corrective_action", "pack-records/:id"]
components: ["record type fda_corrective_action (layout v1, regulated)", "link kinds calibration_record and work_order_step (M320)", "signature slots decision and verification", "IKeyedPackRecords source_ref"]
---

# FDA-39 - Corrective action record

## Requirement

**Corrective action record.** A pack record type that stores: trigger and linked records (work order, instrument, inspection, FDA-28), what happened, the steps taken to identify and correct the problem, the steps to reduce the chance it recurs, who evaluated the affected food and what they concluded, product and lot codes affected (text or picklist), whether affected food was prevented from entering commerce (a recorded decision, not computed), the person who decided, and the verification sign-off. Acceptance (F2): each element is a field; a record cannot be closed with the decision fields empty; AI cannot fill the decision fields. Priority: Must (Pack-1). Source: 21 CFR 117.150(a)(2)(i)-(iv), 117.150(d), 117.190(a)(3), 117.155(a)(3); WOM-30; DI2; SME:WF, AR. Core gap CG1 (refuted: built).

## Grounding

Tag: REUSE (data) with one small gap. Re-verified on main 6bc2978c.

- A regulated pack record type with a layout (fields, statuses, slots, `lock_on_signing`, `required_for_status`, `ai_draft false`) is built; models `hcf_waiver`, `hcf_outside_party_test`, `hcf_impairment` (`Packs.Content/healthcare/healthcare.pack.json`, layouts) and `ald_calibration_record` (`hvac_refrigerant.pack.json:1660`).
- `required_for_status` is enforced at a status change (`Retention/FleetR4RecordRules.cs:198-207`); a closed sealed regulated record answers 409 `record_sealed_regulated` (`Retention/PackRecordService.cs:420-432`).
- Link kinds on disk are the M113 list plus `qualification` (M219, `M219_FleetQualificationOrderColumns.sql:43`); `calibration_record` and a work order step are not kinds.
- Write-once `source_ref` and keyed create: `M236_PackRecordSourceRef.sql`, `Retention/KeyedPackRecords.cs:29-51`.

## Design

- Record type `fda_corrective_action`, regulated, `pack_code food`, simple signature, statuses `draft`, `open`, `closed` (closing), `reclassified` (closing, module status). Fields per spec 3.2: `found_at` (occurrence), `trigger_kind`, `what_happened`, `steps_identify_correct`, `steps_reduce_recurrence`, `evaluated_by`, `evaluation_conclusion`, `product_lot`, `prevented_from_commerce` (yes, no, no_affected_product; no default), `decided_by`, `late_reason`, write-once `source_kind` and `source_id`.
- The decision fields are `required_for_status ["closed"]`. Slot 1 `decision` and slot 2 `verification` (`excluded_sets earlier_signer`, no override); the final signature closes and seals (`lock_on_signing`).
- Link kinds widened by M320 (`calibration_record`, `work_order_step`), rebuilt from the current list.
- `ai_draft false`; no AI path; no field is computed; the layout help says the product never says food is safe or what happens to product.

## SME lens notes

AI persona lenses, not experts; no compliance sign-off. Quality lens (Walter Fontaine persona): the decision about product is a person's recorded decision with no default, so a rushed click cannot say "prevented" by accident [SME]. Calibration lens (Anil Raman persona): link the instrument and the out-of-tolerance record so the person evaluating affected food has the impact list one tap away [SME].

## Acceptance

### FDA-39-AC1: every element is a field, closing needs the decision fields
- **Given** Alpha Foods, site Plant 1, a draft corrective action opened by Lena Ruiz with trigger `calibration`, what happened filled, and the other elements empty
- **When** Lena moves it to `open`, then tries `closed`
- **Then** `open` succeeds; `closed` is refused 422 `required_fields_missing` listing `steps_identify_correct`, `steps_reduce_recurrence`, `evaluated_by`, `evaluation_conclusion`, `prevented_from_commerce`, `decided_by`; no field defaults to a decision value

### FDA-39-AC2: verification closes and seals
- **Given** all elements filled with `prevented_from_commerce` "no_affected_product", Lena signed slot 1 `decision`, and Priya Nair (a different person) holding sign rights
- **When** Priya signs slot 2 `verification`
- **Then** the record status is `closed`, sealed, `records.packrecord.signed` and `records.packrecord.closed` are audited, and Lena trying to sign slot 2 is refused 403 `separation_of_duties`

### FDA-39-AC3: AI, rule, import, sync, API key cannot fill or sign (negative)
- **Given** an AI assistant, an automation rule, an import batch, a sync caller and an API key each acting for Alpha
- **When** each creates a corrective action, sets `decided_by`, or signs slot 1
- **Then** every call is refused (403), one `records.regulatedaction.refused` row per attempt carries the actor kind, nothing is stored, and no approval queue entry exists

### FDA-39-AC4: replay of creation from one source gives one record
- **Given** an approved out-of-tolerance calibration record CAL-0042 and a person confirming a draft with `source_ref draft:calibration:<CAL-0042>:fda_corrective_action`
- **When** the create is sent five times, two at once
- **Then** exactly one record exists with link kind `calibration_record` to CAL-0042 and one `food.action.draft_created` row; the other calls answer the same record, 200

### FDA-39-AC5: tenant isolation of the link target and the record
- **Given** Bravo's calibration record and Nadia Cole of Bravo, Alpha's corrective action
- **When** Lena links Bravo's calibration id to her record, and Nadia reads Alpha's record
- **Then** the link is refused 404 (RLS hides the target) and Nadia's read is 404 with the same body; control: Lena reads her own record, 200

## Resolution (Run 15 R7)
Resolved in the Run 15 R7 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R7 STOP IDLE); evidence: tests FDA39_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
