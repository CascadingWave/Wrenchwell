---
id: FDA-24
title: "Instrument register for monitoring and verification instruments"
module: "Pack D Food (FDA)"
priority: Must
phase: run15
slice: "F2"
round: "R6"
status: Resolved
source: "F2 file row FDA-24 (F2.5); grounding G5 (FDA-24); Addendum PD26"
tag: PARTIAL
decisions: ["PD26", "INV-30", "AST-30", "PD22", "RR1 quick create"]
owner-overlap: "FDA-25 (schedule), FDA-26 (record), FDA-34 (R7 control_type and link), FDA-31 (R7 scan status), FDA-52 and R8 (instrument packet), FDA-56 (R8 guards)"
screens: ["inventory/calibration (list)", "assets/:id (instrument attributes)", "reports/food.instruments_no_schedule"]
components: ["food.pack.json attribute_definitions (instrument_type, range_min, range_max, resolution, monitoring_role, control_ref), asset class Food monitoring instrument", "calibration_profile content key", "IPackRowSource pack_fda_instruments_no_schedule", "CalibrationService (existing flag and list)"]
---

# FDA-24 - Instrument register for monitoring and verification instruments

## Requirement

An instrument is an asset in an instrument class (AST-30, INV-30) with fields: instrument type (temperature, pH, acidity, water activity, scale, other), range, resolution, location, the process or preventive control it monitors (a reference ID from the customer's food safety plan, FDA-34), and the monitoring role. A flag marks it a process monitoring or verification instrument. Acceptance (F2): the flagged list shows each instrument, its next due date and status; an unflagged instrument has no calibration obligation in the pack. Priority: Must (Pack-1). Source: 21 CFR 117.40(f), 117.165(a)(1), 117.190(a)(4)(iv) as cited in F2; INV-30; AST-30.

## Grounding

Tag: PARTIAL. Source: G5 FDA-24, re-verified where marked.

- The flag is the core `asset.measuring_instrument`, set by `CalibrationService.SetInstrumentAsync` (assets.edit at the site, audited, `Inventory/CalibrationService.cs:62-81`, re-read). No second flag is added.
- The flagged list shows each instrument, status and next due (`CalibrationService.PageAsync`, `:102-149`, re-read); status is read only for flagged assets (`InstrumentCalibrationStatus`, `:590-613`, re-read); report `RW-CM-02` and KPI `cmp.calibration_overdue` read the same status (per grounding).
- No instrument-type, range or resolution column exists; the pack route is effective-dated asset attributes through `attribute_definitions` (per grounding, `Packs.Content/healthcare/healthcare.pack.json:2190-2199` shows the item shape, re-read). No asset list filter by attribute exists (per grounding).
- F2 CG6 (instrument on a reading) is stale: built (PEN-45).

## Design

- Content: `attribute_definitions` `instrument_type` (choice: temperature, ph, acidity, water_activity, scale, other), `range_min`, `range_max`, `resolution` (decimal), `monitoring_role` (text), `control_ref` (text 1..120; `control_type` and the link are R7's FDA-34); `subject_kind asset`; `control_ref`, `instrument_type` and `range_*` are `protected`. Asset class "Food monitoring instrument" with no required fields (quick create stays free of 422).
- The `calibration_profile` content key (spec 3.2) is what turns the calibration behaviours of FDA-25 to FDA-28 on for the instrument's site; with the pack off, nothing changes.
- New row source `pack_fda_instruments_no_schedule`: flagged instruments of the caller's sites that have no active PM with `completes_calibration_kind` set and no approved calibration record, with a column "next due differs from schedule". Permission `inventory.view`; definition `food.instruments_no_schedule` with formula text.
- Not built: a list filter by attribute (the register screen shows the values per instrument); person-only on the flag setter (R8 FDA-56).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Calibration lens (Anil Raman persona): range and resolution belong on the instrument because tolerance and trend work depend on them [SME]. Floor lens (Rosalie Thibodeaux persona): one quick-create path with no required fields, or the cooler round never gets registered [SME].

## Acceptance

### FDA-24-AC1: the flagged list shows status and next due; an unflagged asset carries no obligation
- **Given** Alpha (Bayou Foods, synthetic), Plant 1, probe thermometer TH-12 flagged as a measuring instrument with instrument type "temperature", range 0 to 100 and resolution 0.1 entered, an approved calibration record with next due 2027-06-30, and mixer MIX-02 not flagged
- **When** Wei Chen (storeroom lead) opens the calibration list
- **Then** TH-12 appears with its status and next due 2027-06-30 and its attributes, MIX-02 does not appear, and no calibration status is computed for MIX-02

### FDA-24-AC2: the "no schedule" list, and refusals (negative)
- **Given** TH-13 flagged with no PM and no approved record, TH-12 with a calibration PM (completes calibration), and the asset FILL-04 (not an instrument)
- **When** Lena Hart runs `food.instruments_no_schedule`, then a person records a calibration for FILL-04
- **Then** TH-13 is listed and TH-12 is not, and the FILL-04 record is refused 422 `not_an_instrument` with nothing stored; after a calibration PM is linked to TH-13 it leaves the list

### FDA-24-AC3: replay, actors and tenant isolation
- **Given** the flag setter sent twice for TH-13, Nadia Cole (administrator of Bravo) and Ravi Menon (Alpha, Plant 2 only)
- **When** the setter is replayed, and Nadia and Ravi list instruments and read TH-12
- **Then** one `asset.updated` audit row exists for the flag (the second call changes nothing), Nadia sees no Alpha instrument and gets 404 on TH-12, Ravi sees no Plant 1 instrument and gets 404; control: Wei Chen at Plant 1 reads TH-12, 200. (The person-only refusal of an API key on the flag and on the protected attributes is the R8 matrix, FDA-56.)

## Resolution (Run 15 R6)
Resolved in the Run 15 R6 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R6 STOP IDLE); evidence: tests FDA24_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
