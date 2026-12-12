---
id: REF-05
title: "Full charge is effective-dated; revisions and corrections differ; blank is unknown"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R1"
status: Resolved
source: "F5 file row REF-05 (AST-13; PR03 4.6, 7.9; S84 84.106(l)(1)(iii), (v); SME:CL); grounding G1 (REF-05); Run 14 Addendum RR3"
tag: REUSE
decisions: ["RR3", "RR2", "PEN-17", "FL3"]
owner-overlap: "REF-04 (the attribute), REF-06 (type and GWP use the same stack), REF-08 (person-only), REF-24 (R3: restatement of results after a correction), REF-23 (R3: unknown result state), REF-18 (each result stores the value it used)"
screens: ["Appliance (refrigerant/appliances/:id, full charge dialog and history)"]
components: ["attribute ref_full_charge, ref_charge_method, ref_charge_range_low, ref_charge_range_high", "AttributeValueService (as built)", "AttributeRecomputeJob (as built)", "GET /refrigerant/appliances/{id}/summary", "pack_config.positive_attributes"]
---

# REF-05 - Full charge is effective-dated; revisions and corrections differ; blank is unknown

## Requirement

**Full charge is effective-dated; revisions and corrections differ.** Every full charge value has an effective date, how it was determined, who set it and why. A **revision** (the appliance really holds a different charge from a date, for example after a retrofit) adds a new value from that date [V S84 84.106(l)(1)(v): revisions, how determined, dates]. A **correction** (the old value was wrong from the start) is an audited addendum that recomputes the affected results (REF-24). Each calculation stores the value it used. **A blank full charge never produces a rate**: the screen shows "unknown" (never zero, never an estimate).

Priority (F5 file): Must (Pack-1)

Source (F5 file): AST-13; PR03 4.6, 7.9; S84 84.106(l)(1)(iii), (v); SME:CL

Open question (F5 file): Which date applies to a charge revision found later? (Q12)

Acceptance (F5 file): charge 100 lb from 1 Jan, revised to 120 lb on 1 June; a calculation on 15 May uses 100 and one on 15 June uses 120; correcting the 1 Jan value to 90 lb restates earlier results and keeps the old results visible; blank full charge shows "unknown".

## Grounding

Tag: REUSE (mechanism), PARTIAL (display and snapshot rules). CG7 and CG8 are built by Run 9 (PEN-17).
- `ValueAtAsync(subject_kind, subject_id, code, asOf)` returns the value in force on a date (`Assets/AttributeValues.cs:71-72`); `ChainHead` picks the latest correction in a chain; `Head(rows, asOf)`; a correction keeps the effective date of the corrected row (trigger `tg_attribute_value_history_guard`, M092:98-130).
- `calc_run.input_sources` (M092:136-139) names the attribute row an input came from, so "each calculation stores the value it used" is built (`Calculations/CalculationServices.cs:334, 352-361`; kind `attribute`, subject id, attribute code, as-of).
- A correction supersedes every calculation run that read the corrected value and writes a `calc_recompute` addendum on the pack record subject (`Hosting/AttributeRecomputeJob.cs:18-45`; M089:122-138); the old runs are never edited.
- Decimal scale 0 to 6 (M092:29); values are exact JSON strings.
- Blank charge: `ratio_annualized` throws `CalcInputException` for a charge of zero or less (`Calculations/Calculations.cs:46`); the leak-rate classes (R2, RR7) declare the charge input `Required:false` and answer `unknown`. The attribute side is R1: a zero charge must never be storable.

F5-REF-05-1 (stale premise): CG7 and CG8 are built; the restatement flow is the PEN-17 flow. F5-REF-05-3: charge, method and range are separate attributes with separate histories; a revision of charge and method together must use the batch endpoint (one date, all or none, `VehicleAttributeBatch.cs`) or the two drift. The audit rows are per attribute.

## Design

- Attributes (content, protected, effective-dated, scale 4 so one ounce is exact; deviates from G1's scale 3): `ref_full_charge`, `ref_charge_method` (choice, starter names `nameplate`, `measured`, `calculated`, `range`, unverified), `ref_charge_range_low`, `ref_charge_range_high`. Class key `positive_attributes` refuses zero or negative.
- Writing: `POST /assets/{id}/attributes/{code}` or the batch endpoint (`assets.edit` plus class verb `refrigerant.administer`); `editKind` `changed` from a date, or `correction` with a reason of 10 or more characters; the "how determined" is `ref_charge_method`, the "who and why" is the history row (`recorded_by`, `reason`). Help text in the screen explains revision versus correction and that a revision found later is a correction (the back-dated "changed" refusal, F5-REF-03-2).
- Display rule (spec 4.2 summary): a missing value is `{state: "unknown", value: null}`; the screen shows "unknown"; no zero, no estimate anywhere; the transaction stores NULL `full_charge_lb` (REF-09). The range method shows the midpoint derived exactly; the midpoint is never stored.
- Audit: reused `records.attribute.changed` and `.corrected`, `records.attribute.recomputed` (as built), `assets.protectedfield.changed`. Retention: attribute history is append-only and follows the asset.
- Content: the four attribute definitions; help strings in `core/strings/refrigerant.ts`.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette Landry [SME]: full charge by effective date is one of the four things that decide whether a rate is believable; the screen must ask for the charge per circuit [INF].
- Walter Fontaine [SME]: a full charge changed right after an exceeding result should be flagged for review; the audit trail must show who and why [INF]. (The flag is not in the F5 rows; the audit trail is. Noted for R4.)

## Acceptance

### REF-05-AC1: charge by effective date (source acceptance, read side)
- **Given** appliance "RTU-4 circuit A" with `ref_full_charge` 100 from 2027-01-01 and a revision (`changed`) of 120 from 2027-06-01, set by Dana Whitfield with reasons
- **When** a reader asks `GET /refrigerant/appliances/{id}/summary?on=2027-05-15` and `?on=2027-06-15`
- **Then** the first shows 100 (effective 2027-01-01, edit kind changed, Dana, reason) and the second 120 (effective 2027-06-01); `GET /assets/{id}/attributes/ref_full_charge/history` lists both rows in order

### REF-05-AC2: a correction restates earlier results and keeps the old ones visible
- **Given** the history of AC1 and a stored core calculation run (`ratio_annualized` v1 test fixture) dated 2027-05-15 whose input source is the 2027-01-01 charge row
- **When** Dana posts `POST /assets/{id}/attributes/ref_full_charge` `{editKind: correction, effectiveFrom: 2027-01-01, value: 90, reason: "Nameplate re-read on site visit"}` and the recompute job runs
- **Then** a correction row supersedes the 100 row (same effective date, reason kept), the earlier run is superseded by a new run that used 90, the old run and its inputs remain readable, a `calc_recompute` addendum or run link names both, and `GET .../history` shows the chain with the old value visible; the 2027-06-01 revision is unchanged

### REF-05-AC3: blank full charge is "unknown", never zero (negative)
- **Given** a quick-created appliance "WC-2 circuit 1" with no `ref_full_charge`
- **When** a reader asks for its summary, and Tomas Reyes posts an addition to it (REF-09), and Dana sets the charge to 0, to -3, to "ten pounds" and to 12.34567
- **Then** the summary shows `fullCharge {state: unknown, value: null}` and the list shows "unknown"; the transaction stores `full_charge_lb` NULL with warning `full_charge_unknown`; the writes are 422 `value_invalid` ("must be greater than zero", "is not a number", "allows 4 decimal places") and nothing is stored

### REF-05-AC4: a revision found later is a correction (back-dated refusal)
- **Given** charge rows 100 from 2027-01-01 and 120 from 2027-06-01 and a calculation that read 2027-03-01
- **When** Dana posts `changed` 110 from 2027-03-01, then `correction` with effective date 2027-03-01 (no row starts there), then `correction` 100 to 98 on 2027-01-01 with a 6 character reason
- **Then** the first is 422 pointing to correction (a later value exists), the second is 422 "No value of this attribute starts on this date; record a changed value instead.", the third is 422 `reason_required` (10 characters minimum); nothing is written by any of them

### REF-05-AC5: batch revision of charge and method together; permission and isolation
- **Given** a retrofit-sized change of charge 120 to 135 and method `measured` from 2027-09-01, Tomas Reyes (view and create), Dana (administer) and a Bravo administrator
- **When** Dana posts the batch `{effectiveFrom: 2027-09-01, editKind: changed, items [ref_full_charge 135, ref_charge_method measured]}`, Tomas posts the same, and the Bravo administrator posts to the Alpha appliance id
- **Then** Dana's batch writes both rows from one date or none (a bad method value rolls back the charge too); Tomas 403; Bravo 404; negative controls NC1 (Dana reads, 200) and NC2 (a Bravo administrator writes a Bravo appliance, 200)

### REF-05-AC6: replay and concurrency
- **Given** two coordinators correcting the same 2027-01-01 charge row at the same time, and Dana resending a changed value five times
- **When** the calls run
- **Then** one correction wins and the other is 409 `attribute_already_corrected`; the five resends of the same date give one row and four 409 `attribute_effective_date_taken` answers (no duplicates); with a failing audit writer the write rolls back

## Deferred

The restatement of leak-rate results and the "results as calculated that day and as restated" view are R3 (REF-24). The `unknown` result state of the calculation is R3 (REF-23). The review flag for a charge change right after an exceeding result is a Walter Fontaine suggestion outside the F5 rows; it can ride on R4's exceedance work.
