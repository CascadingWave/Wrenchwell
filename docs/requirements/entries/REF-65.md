---
id: REF-65
title: "Closed refrigerant records take addenda only; no reopen, no automation"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R6"
status: Resolved
source: "F5 file row REF-65 (WOM-30; PLT-58; PD20); grounding G5 (REF-65); Run 14 Addendum RR11, RR19, RR29"
tag: REUSE
decisions: ["RR11", "RR19", "RR29", "RR2", "PLT-58", "WOM-30", "FL23"]
owner-overlap: "REF-41 to REF-46 (exceedance, tests, extensions; R4), REF-49 (inspection; R5), REF-53 (plans; R5), REF-56 (EPA submissions; R5), REF-58 (retirement record; R5), REF-70 (AI limits; R7), REF-60 (restamp is an addendum)"
screens: ["Pack record detail (existing: Addendum action)", "Work order detail (existing: use addendum message)"]
components: ["RegulatedActorGuard", "RegulatedActorGate (PackRecordR12Support)", "tg_a_pack_record_guard (M089)", "PackRecordAddendum", "work order seal and WorkOrderTypeSetting.Regulated", "structural scan of refrigerant.pack.json", "AutomationEvaluator (pack records never rule subjects)"]
---

# REF-65 - Closed refrigerant records take addenda only; no reopen, no automation

## Requirement

**Closed refrigerant records take addenda only.** Closed leak work orders, exceedance records, verification tests, inspections, plans and EPA submission records are regulated records: no reopen; corrections by dated addendum with a reason (WOM-30). No rule or automation can sign, close, certify or alter their deadline (PLT-58). A user cannot reopen a closed verification test; a rule action that tries to close one is refused and logged.

Priority (F5 file): Must (Pack-1)

Source (F5 file): WOM-30; PLT-58; PD20; SME:WF, CL

Open question (F5 file): The pack-defined record types need CG1 of the F3 file (stale: CG11 is built)

## Grounding

Tag: REUSE. Everything is generic and built; this entry adds the pack-wide scan, the content flags the other rounds supply, and the refusal tests. No new endpoint, no table, no migration.

- Regulated flag on the record type (`RetentionRecordTypes.cs:46`), layout `lock_on_signing`, closing statuses (`PackManifestValidation.cs:535`), field-level addenda with a reason and `no_addendum` per field, DB guard on closed regulated rows (M089 `tg_a_pack_record_guard`, M215:14-17), person-only gate for create, edit, status, sign, addendum, entry, link (`PackRecordR12Support.cs:240-262`); `RegulatedActorGuard.cs:17-23` allows only a user and refuses `import_batch, rule, sync, ai, system` (and API keys).
- Rules: pack records are never rule subjects, notify only (`AutomationEvaluator.cs:99-110`; structural pin `Run13RoundR5Tests.cs:130-139`); Fleet added no pack-record trigger (FL23) and refrigerant keeps that. Core work orders: closed or sealed answer 409 `use_addendum` (Run 8); a work order is regulated only when its type has `Regulated` (`AutomationEvaluator.cs:125, 141-142`), so the pack must ship the leak work-order types with regulated true and the clocks they start regulated (`PackLegalStops.cs:109-116`).
- Refusal event for pack records: `records.regulatedaction.refused`.

Design:
- Pack-wide structural scan `RefrigerantRegulatedRecordScan` over `hvac_refrigerant/*.pack.json`: every record type is `regulated: true` with a layout, `lock_on_signing` and a closing status, EXCEPT an explicit allowlist (`ald_alert`, RR19, non-regulated so an API import can create it; the clock it starts is regulated); every work-order type for leak work (`ref_leak_inspection`, `ref_initial_test`, `ref_followup_test`, `ref_leak_repair`) is regulated; the regulated PM definitions are regulated; no `rules` content and no rule trigger or action targets a record type of this pack; every performer-bearing layout declares the four stamp fields (REF-60).
- Reopen: a status change from a closing status back to open on a regulated pack record is refused 409 `record_closed_use_addendum` with `records.regulatedaction.refused` in its own transaction; a verification test (an entry that has reached `held` on the exceedance record, R4) cannot be set back. If R4's entry mechanism does not lock a held entry, the additive layout key is requested from R4 and the scenario stays red until it exists (spec risk 6).
- Actor matrix: user (allowed), API key, import batch, rule, sync, AI, system: refused with the audited refusal for create, edit, status, sign, close, addendum, entry and link on a regulated type.
- Addendum: person, reason (existing length rule), dated by the DB clock, original kept, `no_addendum` fields refused; REF-60's restamp is one kind of addendum.
- AI limits (REF-70, R7) reuse this scan and add the hidden draft buttons.

## Design

- Events: reuse `records.regulatedaction.refused`, `records.packaddendum.created`, the work-order refusal event of the evaluator; none new.
- RS isolation: addendum and status routes resolve ids under RLS; foreign id 404 with the unknown-id body.
- Retention: closed records follow REF-64; addenda follow their record.
- Screens: existing record detail shows "Closed. Corrections are added as dated addenda." and offers Addendum, never Reopen, for these types.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette (compliance manager lens): a closed record that can be reopened is a record that can be quietly changed; the original plus a dated addendum is what an inspector can trust [INF].
- Walter (plant engineer lens): a closed work order with a wrong completion date is a fact of life; the addendum path must be quick or people will work around it [INF, U].

## Acceptance

### REF-65-AC1: a user cannot reopen a closed verification test (source acceptance)
- **Given** exceedance record EX-12 on RA-114 with a follow-up test entry that reached `held`, and the record closed by Dana Whitfield
- **When** Hannah Pruitt (a person with `pack_records.edit`) tries to set the test entry back to open and the record back to open
- **Then** both are refused 409 `record_closed_use_addendum`, nothing changes, and `records.regulatedaction.refused` is written for each in its own transaction

### REF-65-AC2: a rule that tries to close or alter a regulated record is refused and logged (source acceptance)
- **Given** an Alpha rule whose action is "close work order" and a regulated leak work order WO-3301 (type `ref_leak_repair`), and a second rule configured to target a field of an exceedance pack record
- **When** the rule fires on WO-3301, and the second rule is saved
- **Then** WO-3301 stays as it is and the refusal is logged by the evaluator's existing event; the second rule is refused at save because pack records are never rule subjects (notify only); a rule that only notifies about the record is accepted

### REF-65-AC3: non-person actors cannot act on a regulated record
- **Given** an exceedance record EX-12 (open), an Alpha API key, an import batch, a sync replay, an AI source and a system job
- **When** each tries to edit a field, change status, sign, add an entry, link and close
- **Then** every attempt is 403 `regulated_action_person_only` (or the actor's equivalent refusal) with `records.regulatedaction.refused` carrying the actor kind and source, nothing changes, and the same calls by Hannah succeed where her rights allow; the non-regulated `ald_alert` can be created by an API import (actor type API) and the 30-day clock it starts stays regulated

### REF-65-AC4: corrections are dated addenda with a reason; the original stays
- **Given** a closed retrofit or retirement plan PL-7 with completion date 2028-03-31 (entered wrongly)
- **When** Hannah adds an addendum changing the completion date to 2028-02-29 with reason "Date copied from the old plan", and then tries one without a reason, one on a `no_addendum` field, and a direct SQL update of the closed row
- **Then** the first is stored with the DB-clock time and her name beside the unchanged original and the record reads both, the reasonless one is 422, the `no_addendum` field is refused, and the SQL update is refused by the M089 guard

### REF-65-AC5: the pack-wide scan holds for every record type
- **Given** the shipped `hvac_refrigerant` content from rounds R1 to R5
- **When** `RefrigerantRegulatedRecordScan` runs on every build
- **Then** every record type is regulated with a layout, signing lock and a closing status except `ald_alert`; the four leak work-order types and the regulated PMs are regulated; a content change that sets an exceedance, test, inspection, plan, EPA submission or retirement type to non-regulated fails the build with the type code named

### REF-65-AC6: other organization, replay and concurrency (cross-org)
- **Given** Alpha's closed EX-12, a Bravo administrator, and addendum operation id OP-21
- **When** the Bravo administrator posts an addendum on EX-12's id, Hannah posts the same addendum with OP-21 five times, and two persons add addenda to the same field at the same moment
- **Then** the Bravo call is 404 with the same body as an unknown id (negative control NC1: Hannah's addendum, 200; NC2: Bravo's addendum on its own record, 200), the replays store one addendum, the concurrent pair store two addenda with distinct sequence numbers and no lost write, and a failing audit writer rolls back the addendum

## Deferred

Hidden AI draft buttons and the refusal lists for AI features (REF-70, R7); a customer setting that lets a second person approve a reopen is not built (the product never allows reopen of these types).
