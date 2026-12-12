---
id: FLT-15
title: "Odometer and engine-hour meters on the vehicle class, reading from a pack record"
module: "Pack B Fleet (FLT)"
priority: Should
phase: run13
slice: "F4"
round: "R1"
status: Resolved
source: "F4 file row FLT-15 (F4-B); grounding G1 (FLT-15); CORE AST-22, PMS-20, PMS-03"
tag: PARTIAL
decisions: ["FLD7", "Run 13 Addendum FL2", "Run 13 Addendum FL15", "Run 13 Addendum FL24"]
owner-overlap: "AST-22 and PMS-20 (meters, built), PMS-03 (calendar maximum with a meter trigger), MOB-17 (range checks), FLT-20 and FLT-23 and FLT-35 (consumers, R2 and R3)"
screens: ["Asset detail meters panel (existing)", "Fleet vehicles (lazy route fleet/vehicles)"]
components: ["ClassMeterProvisioner (new, Meters)", "MeterReadingService.SubmitAsync (reuse)", "PackRecordService (meter_code field)", "app.asset_class.pack_config.meters"]
---

# FLT-15 - Odometer and engine-hour meters on the vehicle class, reading from a pack record

## Requirement

**Odometer and engine-hour meters.** The fleet class carries an odometer meter and, where fitted, an engine-hours meter (AST-22, PMS-20). A DVIR and a periodic inspection offer an optional meter reading with unit and range checks (MOB-17); a lower reading than the last is flagged, not silently accepted; replacing a cluster or ECM is a meter change event that starts a new series. Meter-triggered PMs keep a calendar maximum where regulated (PMS-03). No source read requires a meter reading on any record; this is for maintenance scheduling.

Priority (F4 file): Should (Pack-1)

Source (F4 file): CORE AST-22, PMS-20, PMS-04, MOB-17; SME:TB, AR; INF (no 396 paragraph read requires a reading)

Open question (F4 file): none

## Grounding

Tag: PARTIAL. REUSE: meters with units, history, rollover, replacement as a new epoch, the lower-reading flag, plausible range, the calendar maximum beside a meter trigger. NET-NEW (Round 1 glue): provisioning the two meters from the class and a reading written from a pack record field. Verify, do not rebuild (FL2).

- Decrease or conflict is stored, flagged, not current, a `meter_decrease` data-quality item, reason required (rollover, replaced, correction): `Modules.Meters/MeterReadingService.cs:24-33,170-184`; epochs `:176`; `MeterService.ReplaceAsync` ends the epoch and starts a new one (`MeterService.cs:159-172`, `assets.edit`).
- Range: `PlausibleMin` and `PlausibleMax` on the meter (`MeterImportTemplates.cs:244`).
- History counts a reading only when not flagged (`MeterHistoryService.cs:20-22`).
- Reading from a step: `IStepMeterReadings.RecordFromStepAsync` `Meters/StepMeterReadings.cs:16-27` (source `manual`, `source_ref` = step id).
- Calendar maximum beside a meter trigger: `PmGenerator.cs:319`; the pack PM provisioner builds event and calendar triggers only (`PackPmDefinitions.cs:77-90`).
- Operator and Driver hold `meters.view` and `meters.create` (`TenantProvisioning.cs:77`). Not found by `class_meter`, `default_meters`, `meters_for_class`.

F4- findings:
- F4-FLT-15-1: "meter change event" in F4 maps to `ReplaceAsync` and the rollover classification (PMS-20); nothing new.
- F4-FLT-15-2: a DVIR or inspection reading does not reach `app.meter_reading` today because only a checklist number step writes one. R1 adds a layout field attribute `meter_code` that writes through the meter service; the DVIR layout (FLT-23) and periodic layout (FLT-35) use it in R2 and R3.
- F4-FLT-15-3: the calendar maximum for a meter PM is PMS-03 (and `PmGenerator.cs:319`), as F4 also says, not PMS-04; the pack PM provisioner accepting a meter trigger is FLT-20 (R3).

## Design

- Data: class `pack_config.meters` (FLT-12 column): `[{code: "odometer", name: "Odometer", kind: odometer, unit: "mi", plausible_min: 0, plausible_max: 2000000, auto_create: true}, {code: "engine_hours", name: "Engine hours", kind: hours, unit: "h", plausible_min: 0, plausible_max: 200000, auto_create: false}]`. The unit is data and an administrator may switch it to km per meter at the site (existing meter edit).
- `ClassMeterProvisioner` (Meters, behind a contract in `Assets.Contracts`): when an asset is created in, or moved into, the class it creates every `auto_create` meter that is missing (idempotent by class meter code); engine hours is added on demand ("Add engine-hour meter", existing meter create) where fitted. Existing vehicles get meters at their next save or by the switch-on observer for assets already in the class.
- Reading from a record: a layout field with `meter_code` (kind decimal, optional) makes `PackRecordService.CreateAsync` call `MeterReadingService.SubmitAsync` with source `manual`, `source_ref` = the pack record id, reading time = the record's `occurred_at` field when present; a refusal (range, decrease without reason) refuses the record with the meter service's message; a flagged decrease is stored and flagged as for any reading. No reading is required on any record.
- Audit: `assets.meter.class_provisioned` (meter code, asset, class) and `meters.reading.recorded_from_record` (reading id, record id) in the same transaction; existing meter events unchanged. Retention: readings as built. RS: isolation.
- Screens: none new; vehicle detail and the meter panel as built; Fleet vehicles shows the last odometer.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: odometer drives PM scheduling and nothing in the rules requires it on a report, so it must stay optional on a DVIR or drivers will skip the whole form [INF].
- Rosalie Thibodeaux [SME]: a cluster swap resets the odometer; if the app calls the new low number an error the shop will stop entering them, so replacement must be the one clear action [INF].

## Acceptance

### FLT-15-AC1: class meters appear on save, once (source acceptance)
- **Given** class Vehicle with `meters` odometer (auto create) and engine hours (on demand), and Hannah Pruitt saving vehicle T-101 on 2027-02-02
- **When** the vehicle is saved, saved again, and then moved out of and back into the class
- **Then** exactly one meter "Odometer" (unit mi, range 0 to 2,000,000) exists, one `assets.meter.class_provisioned` row is written, engine hours does not exist until "Add engine-hour meter" is used

### FLT-15-AC2: a lower reading is flagged, not silently accepted
- **Given** odometer readings 125,400 mi on 2027-02-01 and the PM due list using it
- **When** a driver with `meters.create` enters 125,100 on 2027-02-03 with no reason, and then with reason "Correction"
- **Then** the first is refused asking for a reason (rollover, replaced, correction); the second is stored with the decrease flag, is not the current reading, appears as a `meter_decrease` data-quality item, and the PM due date still uses 125,400

### FLT-15-AC3: replacing a cluster starts a new series
- **Given** the odometer above and a user with `assets.edit`
- **When** on 2027-03-01 Hannah uses Replace meter with reason "Instrument cluster replaced" and a first reading of 12 mi, and on 2027-03-04 a reading of 340 is entered
- **Then** epoch 1 ends on 2027-03-01 with its last reading, epoch 2 starts at 12 mi, the 340 reading is accepted as current without a decrease flag, and the history shows both epochs

### FLT-15-AC4: reading from a pack record, range check (negative)
- **Given** a test layout with a field `odometer` carrying `meter_code` "odometer" and a driver record for T-101 with occurred-at 2027-03-04 06:10 Chicago
- **When** the record is saved with odometer 340, and another with 9,999,999
- **Then** the first creates a reading with `source_ref` = the record id and reading time 2027-03-04 06:10 and one `meters.reading.recorded_from_record` row in the same transaction; the second is refused 422 "Reading is outside the plausible range 0 to 2,000,000" and the record is not created; a record with the field empty is created with no reading

### FLT-15-AC5: calendar maximum is kept (verification)
- **Given** a regulated PM on T-101 with a meter trigger of 25,000 mi and a hard maximum of 12 calendar months, last done 2027-01-10
- **When** the odometer advances by only 3,000 mi in the next year
- **Then** the due date is 2028-01-10 from the calendar maximum, not blank (existing `PmGenerator` rule, verified by the test)

### FLT-15-AC6: isolation with negative control
- **Given** T-101's odometer in Alpha, an administrator of Bravo and an Alpha user with `meters.view` only at Depot South
- **When** each reads `GET /meters?assetId=T-101` and posts a reading
- **Then** both get 404 with the same body and no reading row is written; negative control NC1 (a driver at Depot North reads, 200) and NC2 (posts a reading, 200)

## Deferred

The DVIR and periodic layouts that use `meter_code` are FLT-23 (R2) and FLT-35 (R3); a native meter field on the DVIR screen is part of the native half and a human check (FL24). The pack PM definition accepting a meter trigger is FLT-20 (R3).
