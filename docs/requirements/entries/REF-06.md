---
id: REF-06
title: "Type, GWP, category and rule set are effective-dated; retrofit event"
module: "Pack C Refrigerant (REF)"
priority: Should
phase: run14
slice: "F5"
round: "R1"
status: Resolved
source: "F5 file row REF-06 (S84 84.102 Retrofit; PR03 4.6; SME:CL); grounding G1 (REF-06); Run 14 Addendum RR1, RR2, RR3"
tag: PARTIAL
decisions: ["RR2", "RR3", "PEN-17", "FL4"]
owner-overlap: "REF-05 (same attribute stack), REF-09 (the transaction snapshot), REF-53 (R5: retrofit or retirement plan link), REF-12 (R2: post-retrofit reason code), REF-65 (R6: addenda only on a closed record)"
screens: ["Appliance (start a retrofit record from the asset page)", "Pack record form (existing generic route, layout refrigerant_retrofit)"]
components: ["record type and layout refrigerant_retrofit", "RetrofitRecordRules (IPackRecordTypeRules)", "IAttributeBatchPort (Assets.Contracts)", "attribute ref_refrigerant_type, ref_gwp, ref_category"]
---

# REF-06 - Type, GWP, category and rule set are effective-dated; retrofit event

## Requirement

**Type, GWP, category and rule set are effective-dated too.** A retrofit event (from refrigerant, to refrigerant, date, plan link) changes type and GWP from its date and may change the advisory in REF-03. Old records show the values in force when they were made.

Priority (F5 file): Should (Pack-1)

Source (F5 file): S84 84.102 "Retrofit"; PR03 4.6; SME:CL

Open question (F5 file): none

Acceptance (F5 file): retrofit on 1 May; a May 2 addition shows the new type; an April addition still shows the old type.

## Grounding

Tag: REUSE (attributes) plus PARTIAL (retrofit event record).
- Same attribute stack as REF-05. "Old records show the values in force when made" is `ValueAtAsync` at the record's occurred-at and the layout `prefill_from: attribute:<code>` snapshot (`PackManifestValidation.cs:50`, FL4). For the transaction, which is a pack-own row, the snapshot is the `appliance_snapshot` column read as of the service date (REF-09).
- A retrofit event "from, to, date, plan link" is a pack record type with fields and a `pack_record_link` of kind `pack_record` to the plan (`app.pack_record_link`, M113:36-60).
- F5-REF-06-1: a retrofit is two or more attribute rows from the same date (type, GWP, maybe category); writing them with the batch path keeps them coherent. The record is the person-visible event and its create writes the batch in the same unit through a new additive service call; otherwise the record and the attribute change are two unrelated actions. The generic hook is `IPackRecordTypeRules.CreatedAsync` (`Modules.Retention/InspectionRecordRules.cs:15-25`).
- F5-REF-06-2: GWP is a function of the type from a list, so entering it by hand duplicates a fact ("one owner per fact"). The GWP table is not collected (Q5): `gwp_by_type` ships empty and `ref_gwp` is customer-entered with `ref_gwp_source`; when a verified content version fills the map, the display reads it unless an attribute value exists.
- A back-dated "changed" value is refused when a later value exists or a calculation read the date (`AttributeValues.cs:240-262`).

## Design

- Record type `refrigerant_retrofit` (regulated, statuses `open`, `recorded` closing) and layout in spec 5.4: `appliance` (asset_ref, required), `retrofit_date`, `from_refrigerant` (prefilled from the type in force), `to_refrigerant`, `to_gwp`, `to_category`, `edit_kind` (`changed` default, or `correction`), `reason`, optional `plan_record` link. Occurrence field `retrofit_date`.
- `RetrofitRecordRules : IPackRecordTypeRules` (Retention): `PrepareAsync` checks the person, `pack_records.create` and `refrigerant.administer` at the appliance's site and that `from_refrigerant` equals the type in force on the date (else 422 `retrofit_from_mismatch`); `CreatedAsync` writes the attribute batch from `retrofit_date` through `IAttributeBatchPort` (all or none, same transaction): type, GWP when given, category when given. A rejected batch (value outside the choices, back-dated conflict) rolls back the record: 422 with the pointer to `correction`. Person only: the regulated gate refuses import, rule, sync, AI and API-key sources.
- Effects: from the retrofit date the summary shows the new type and GWP, the advisory is re-read on that date (REF-03), and the next transaction snapshots the new type; transactions already stored keep their snapshot (immutable), so an April addition still shows the old type.
- Audit: `records.packrecord.created`, `records.attribute.changed` (or `.corrected`) per attribute, new `refrigerant.retrofit.applied`; reused `assets.protectedfield.changed`. Retention: regulated pack record, policy in R6.
- The retrofit does NOT start the plan clocks (R5 REF-53) and does not set the reason code of a later addition (R2 REF-12).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette Landry [SME]: an addition made right after a retrofit is coded "leak service" by habit; the retrofit date on the record is what lets a later round warn about it [INF].
- Anil Raman [SME]: keep the old type visible on old records; reliability history must not be rewritten by a retrofit [INF].

## Acceptance

### REF-06-AC1: retrofit on 1 May changes the type from that date (source acceptance)
- **Given** appliance "WC-2 circuit 1" with `ref_refrigerant_type` R-404A from 2027-01-01 (starter designation used as test data), and Dana Whitfield (coordinator)
- **When** she creates a `refrigerant_retrofit` record with `retrofit_date` 2027-05-01, from R-404A, to R-448A, GWP 1387 entered with its source in the reason, edit kind changed; then Tomas Reyes posts an addition occurred on 2027-04-20 (posted late on 2027-05-02) and another occurred on 2027-05-02
- **Then** the summary on 2027-04-30 shows R-404A and on 2027-05-02 shows R-448A and GWP 1387; the April addition's snapshot shows R-404A, the May 2 addition's R-448A; the transactions' stored snapshots are unchanged afterwards

### REF-06-AC2: the record and the attributes are one unit; a bad value rolls everything back
- **Given** the same appliance and Dana
- **When** she creates a retrofit record whose `to_category` is "walk in" (not a choice), then one with a valid category
- **Then** the first is 422 and neither the record nor any attribute row exists; the second creates the record and one attribute row per changed attribute from the date, writes `records.packrecord.created`, `records.attribute.changed` per row and `refrigerant.retrofit.applied`, all in one transaction (a failing audit writer rolls all of it back)

### REF-06-AC3: a retrofit found later is a correction (negative)
- **Given** a type change already recorded from 2027-06-01 and a calculation that read 2027-05-15
- **When** Dana creates a retrofit dated 2027-05-01 with edit kind `changed`, then with edit kind `correction` and a reason of 4 characters, then `correction` with a reason of 20 characters naming the source
- **Then** the first is 422 pointing to correction; the second is 422 (reason of 10 or more characters required); the third creates the record and the correction rows, superseding the head of each chain, with the old values still visible in the history

### REF-06-AC4: permission and person only
- **Given** Tomas Reyes (view and create), a coordinator without `pack_records.create`, a service account (API key) and a rule that tries `set_field` on `ref_refrigerant_type`
- **When** each tries to create a retrofit record or write the attribute
- **Then** Tomas 403 (`refrigerant.administer` missing), the coordinator without `pack_records.create` 403, the API key 403 `regulated_action_person_only` with `records.regulatedaction.refused` or `assets.protectedfield.refused`, the rule action is refused and audited; nothing is written by any of them

### REF-06-AC5: isolation
- **Given** an Alpha appliance, a Bravo administrator and an Alpha user at Plant 2 only
- **When** each creates a retrofit record for the Alpha appliance id
- **Then** both get 404 with the same body as an unknown id; negative controls NC1 (Dana creates, 200) and NC2 (a Bravo coordinator creates for a Bravo appliance, 200)

### REF-06-AC6: replay and concurrency
- **Given** the record create sent five times with one operation id, and two coordinators creating a retrofit for the same appliance and date at the same time
- **When** the calls run
- **Then** the five give one record and one attribute set (200 after the first); of the two concurrent creates one wins and the other is 409 `attribute_effective_date_taken` with no record and no attribute rows written for it

## Deferred

The link to the retrofit or retirement plan and the plan clocks are R5 (REF-53); the post-retrofit reason code and the warning for an exceeding addition within seven days of a retrofit are R2 and R4; a GWP derived from the content table is shown only when a verified content version loads the table (Q5).
