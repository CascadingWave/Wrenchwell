---
id: PEN-45
title: "Instrument on a reading and readings by instrument and date range"
module: "Pack enablement (PEN, Module K)"
priority: Should
phase: run9
slice: "K"
round: "R6"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-K-pack-enablement.md K5 row PEN-45; CG-35; F2 CG6; FDA-29, 33; grounding K5.md section PEN-45"
tag: NET-NEW
decisions: ["PK12", "Addendum D19", "Addendum D28", "Addendum D29", "Addendum D30"]
owner-overlap: "INV-30 and calibration_record (instrument calibration, CalibrationService.ImpactAsync), AST-30 (check-out gate, instrument flag), WOM-13 step result, WOM-48 inspection_reading (insert-only), PEN-44, FDA-24 to FDA-33 (Food pack, not built)"
screens: ["Work order step entry: Instrument picker beside the reading (existing step entry)", "Instrument readings list: filter by date range (existing list pattern, on the instrument's asset detail)"]
components: ["WorkOrderStepService (instrument validation)", "InspectionReading insert (instrument copied)", "CalibrationService.ImpactAsync (extended)", "IInstrumentCalibration (reused)"]
---

# PEN-45 - Instrument on a reading

## Requirement

Full source text: "**Instrument on a reading.** A reading step can name the **instrument** used (an asset, AST-30). A query lists readings by instrument and date range" Priority: Should (Later). Source: CG-35; F2 CG6; FDA-29, 33. Open question: none.

## Grounding

Tag: NET-NEW. REUSE: the measuring-instrument flag on the asset, calibration records and their status seam, the impact list. NET-NEW: the instrument field on a reading, its validation, the query.

- An instrument is an asset with `app.asset.measuring_instrument boolean DEFAULT false` (M060_InventoryLinks.sql:81; entity Run5Inventory.cs:352; route `PUT /assets/{id}/measuring-instrument`, InventoryR4Endpoints.cs:74-75, `Areas.Assets, Actions.Edit`).
- `app.calibration_record` (M065 about :48; number "CAL-", `result pass|fail|adjusted`, `next_due`); status seam `IInstrumentCalibration` (InventoryR4Contracts.cs:70); out-of-calibration blocks check-out per AST-30 (Custody.cs, M028).
- Impact list: `CalibrationService.ImpactAsync` (CalibrationService.cs:467-485) uses `WorkOrderAsset` lines of the instrument itself and states the limitation "Work where the instrument was used but not listed on the order is not shown" (`ImpactLimitation`, :56-58).
- No instrument column on `work_order_step`, `inspection_reading` or `inspection_record` (K5.md: not found by instrument over M037, M038, M039 and the Work module).
- `inspection_reading` is insert-only (`tg_reject_update`, M037 about :775), `uq_inspection_reading_step`.

SAF findings:
- SAF-45a: INV-30 and FDA-24 say "instrument class"; the code uses a per-asset `measuring_instrument` flag (M060), not a class. AST-30's portable flag is on the class (Custody.cs:11). The K text "an asset, AST-30" is read as "an asset with the measuring-instrument flag (INV-30)", and the entry states it so.
- SAF-45b: this row closes the documented limitation of `ImpactAsync` (FDA-29 impact list by reading instead of by asset line).
- SAF-45c: `inspection_reading` is insert-only, so the instrument is copied from the step at the moment the reading row is created; it is never updated.

## Design

Approach (D19: additive columns on result tables, no pack branch). The addendum's component list names a "reading_instrument link"; columns on the two result tables carry the same fact without a join table, and both are additive (disclosed here).

Schema (new migration, number assigned at build; no table rewrite): on `app.work_order_step` add nullable `instrument_asset_id uuid` and `instrument_reason text` (result-side columns, not the frozen snapshot columns); on `app.inspection_reading` add the same two columns, written only at insert. FKs `(org_id, instrument_asset_id)` to `app.asset (org_id, id)`; `ck_*_instrument_reason CHECK (instrument_reason IS NULL OR char_length(btrim(instrument_reason)) BETWEEN 3 AND 400)`. Index on `(org_id, instrument_asset_id)` for the query. `instrument_reason` is set only when an overdue or out-of-service instrument was chosen anyway.

Validation (service, in the recording transaction): the asset must belong to the caller's organization and be visible (else 404 `asset_not_found`, the same answer as for an unknown id); it must have `measuring_instrument = true` (else 422 `not_a_measuring_instrument`); its status from `IInstrumentCalibration` must be in date and in service, otherwise the request needs `instrumentReason` (422 `instrument_reason_required`, message: "This instrument is overdue for calibration or out of service. Give a reason to use it."); with a reason the reading is accepted and the reason stored. Only number (reading) steps accept an instrument; other step types refuse with 422 `step_not_a_reading`. Once the order is completed the instrument can be changed only by an addendum (existing WOM-30 addendum route; the addendum records the corrected instrument and reason beside the original, which is kept and still returned by the query with an "amended" marker), never in place.

Query: `GET /instruments/{assetId}/readings?from=2026-03-01&to=2026-03-31&page=` (permission `assets.view` on the instrument's site AND `work_orders.view` on the reading's site; a row the caller may not see is omitted, with no count and no hint). Dates are site-local calendar dates of the work order's site, inclusive, from the occurred-at of the reading; a range over 366 days is refused with 422 `range_too_long`; `from` after `to` gives 422 `range_invalid`. Response rows: reading id, source (`work_order_step` or `inspection_reading`), work order id and number, step name, value and unit, occurred-at local date and time, in-tolerance flag, performer, instrument reason if any. Sort by occurred-at ascending. The query unions both result tables.

`CalibrationService.ImpactAsync` is extended to add the readings that named the instrument between the last in-tolerance calibration and the out-of-tolerance finding, so the impact list no longer shows only orders that carry the instrument as an asset line; the old `ImpactLimitation` text is removed when this lands.

Audit event: `workorders.reading.instrument_named` (same transaction as the result; payload: source, step or reading id, instrument asset id, reason when given). Retention: no new table and no new record type (columns on registered tables follow them). Export: new columns exported with their tables. Screens: an Instrument picker (search by tag, pick from instruments; scan is the existing scan helper) on the existing step entry; a "Readings" tab on the instrument's asset detail with a date range filter, on the existing list pattern; strings in a lazy string file.

Protected attributes: none. AI cannot name or change an instrument (it has no write path to step results; D30 stated for completeness).

RS: tenant isolation (composite FK, RLS on both tables unchanged, same-404 rule) and audit; export and retention only by the registered parent tables. No role or signature change.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.

- Anil Raman [SME]: an impact list is false comfort if it only finds orders that list the instrument as an asset; the link on the reading is what makes "everything this gauge touched" true [SME].
- Colette Landry [SME]: a technician in a mechanical room needs to pick the gauge in one step, and a gauge past its date should warn and ask why, not silently disappear from the list [INF].

## Acceptance

### PEN-45-AC1: a reading names its instrument and the query finds it

- **Given** instrument TH-07 (measuring_instrument true, calibration in date to 2026-09-30) at the Baton Rouge plant, and a work order on cooler C-04 with a number step "Cooler temperature"
- **When** the technician records 4.2 degrees C at 2026-03-12 09:40 America/Chicago with instrument TH-07, and a manager calls `GET /instruments/{TH-07}/readings?from=2026-03-01&to=2026-03-31`
- **Then** one row lists the reading with order number, step, 4.2 degrees C, local time 2026-03-12 09:40 and the performer; the same query with from 2026-04-01 returns no rows; and an inspection reading made with TH-07 on 2026-03-20 appears in the March list too

### PEN-45-AC2: wrong asset, overdue instrument, wrong step type (negative paths)

- **Given** TH-07, a pump P-9 that is not a measuring instrument, instrument TH-02 overdue since 2026-02-28, and a text step
- **When** the technician names P-9 on a reading, names TH-02 without a reason, names TH-02 with the reason "spare unit, calibrated one at the other plant", and names TH-07 on the text step
- **Then** the answers are 422 `not_a_measuring_instrument` "This asset is not marked as a measuring instrument.", 422 `instrument_reason_required` "This instrument is overdue for calibration or out of service. Give a reason to use it.", success with the reason stored, and 422 `step_not_a_reading` "Only reading steps can name an instrument."; refused requests store nothing

### PEN-45-AC3: the impact list now finds readings by instrument

- **Given** TH-07 failed a calibration on 2026-03-25 (as-found out of tolerance), its last good calibration was 2026-01-10, and readings naming TH-07 exist on 2026-02-14 (order not listing TH-07 as an asset line) and 2026-04-02
- **When** the impact list for the failed calibration is opened
- **Then** the 2026-02-14 reading is listed with its order; the 2026-04-02 reading is not (after the finding); and the "not listed on the order is not shown" limitation text is gone

### PEN-45-AC4: tenant isolation with a negative control

- **Given** organization A with TH-07 readings and organization B with an instrument of its own
- **When** a user of B calls the readings query with A's TH-07 id and records a reading naming A's TH-07 id; and a user of A who works only at the Shreveport plant queries a Baton Rouge instrument
- **Then** each request answers 404 `asset_not_found` with the same body as an unknown id, no reading row is stored, and the query leaks no count; control (NC1_, NC2_): the owner context reads and writes A's reading columns and is not refused

### PEN-45-AC5: audit is written in the same transaction

- **Given** the reading of AC1
- **When** the audit writer is forced to fail, and then succeeds
- **Then** on failure the step result is not saved; on success `workorders.reading.instrument_named` carries the step id, TH-07 and the actor (and the reason in the TH-02 case)

### PEN-45-AC6: insert-only readings keep the instrument

- **Given** an inspection reading recorded with TH-07
- **When** a client attempts to change the instrument on that reading, and separately to change the instrument on a completed order's step
- **Then** the reading update fails at the database (insert-only trigger), and the step change is refused with the message that a completed order is changed by addendum only; after an addendum naming TH-02 with reason "wrong gauge chosen", both the old and the corrected instrument are visible

## Deferred

Instrument classes (SAF-45a) and the food-pack screens FDA-24 to FDA-33 are not built; no pack content is shipped in this run.

## Resolution (Run 9 R6)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 7aa9047d (QA, before the code; WIP d89cf392); code 6200dda0 and e30c2845 (M100 and the R6 backend), 45c70b07 and dd07ffb1 (screens), dccd6bbe (QA fixes of its own red tests).
- Suites: unit 2211/2211; structural Run9RoundR6 64/76 red -> 76/76, regression slices 138/138, 19/19, 101/101; integration R6 120/120 red -> every R6 class green (Checklist 15, PartCheck 10, Coupling 7, Validity, Instrument, TimedEntry 10, Sweep 2, Isolation 61), regression Checklist|Step 213/214 (the then test-side PEN44_AC3, fixed), Timeline|Meter 65, Calibration|Instrument|Inspection 73, Part|Stock|Inventory|Purchas 268/270 (the two then test-side PEN46 tests, fixed), Reminder|Notification 51, Isolation 1527, Run9.R5|R5Fix|R5K684 82; frontend R6 specs 18 red -> 19/19, full 2021/2021; ng build initial 599.00 kB of 600 kB; E2E run9-r6 first pass 3/3, then 3/3 twice; route sweep 2/2 (staff 104/112, operator 10/11, 0 errors); run9-r1..r5 + assets-r4 + locations-r4 21/21 (covers the E2E owed since R5-FIX and K684); 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Couplings, derived validity, limit sets, instruments, part checks and timed entries are RS for Owner (Gate 5: K704-K716). Deferred UI recorded in finding R9-F21. The orchestrator closes after merge.
- This entry: instrument picking on the technician step screen is deferred (R9-F21; API built and tested; the readings list is built).
