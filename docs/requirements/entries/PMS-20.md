---
id: PMS-20
title: "Meter readings (consumption by PM triggers)"
module: "Preventive maintenance (PMS)"
priority: Must
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/grounding_B1.md row PMS-20; grounding_A.md section 3 (meters exist); Addendum v1 D7, M050"
parent: "PMS-20 (Module B). Evidence PR03 4.7. Round R4."
decisions: ["Addendum D7", "DB5", "AST-22"]
owner-overlap: "PMS-04 (meter trigger), existing Meters module (Run 1), PMS-07, PLT-56"
screens: ["scr-pm-meter-forecast"]
components: []
---

# PMS-20 - Meter readings (consumption by PM triggers)

## Requirement

Full source text: "Meter readings: entry by mobile, manual form, CSV or API; units; source; history; rollover handling; outlier flag. A meter change event (replacement, reset or rollover) starts a new series without losing the old one. A lower reading than the last is flagged, not silently accepted. Corrections and backdated readings are made by audited addendum only; the original reading stays visible (PR03 4.7). Writes record the actor type (PR03 7.5)."

Screens: scr-pm-meter-forecast (panel in scr-pm-detail: readings used, flags, usage rate); the reading entry and history screens already exist. Permission area: existing meters permissions for entry and correction; scheduling.view for the panel.

REUSE (a finding: the body of this row is largely built): `backend\src\Wrenchwell.Modules.Meters` (`MeterReadingService.SubmitAsync` single path, `MeterHistoryService`, epochs, plausible min/max/max_rate, flags, supersedes, append-only `meter_reading`, sources manual|api|csv|scan, idempotency by source_ref) [V grounding_A section 3]. NET-NEW only: the consumption side for PM triggers. A reading-consumption cursor per PM trigger (M050), a usage-rate estimate (rolling average of the last N readings, N as rule data), and the rule that flagged readings (lower, outlier, unresolved) are not used until resolved. The Meters write path is not changed. Audit: `meters.reading.consumed_by_pm` is NOT an event; the cursor only. Cycles are audited as `scheduling.pmcycle.generated`.

Decision (D7): imported readings (CSV, API) count. Rollover, reset and replaced meter use the existing epochs: the PM baseline moves only by an explicit meter-change event, so reading 0 on a new meter never creates a spurious cycle. A correction by addendum re-evaluates the trigger and the audit shows the correction. Units are fixed per meter; no conversion.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Anil Raman [SME]: validated meters (units, rollover, outliers, source); history never deleted [V].
- Rosalie Thibodeaux [SME]: scan a QR code, type one number [V].
- Marcus Delacroix [SME]: the forecast date is a planning aid, never the due test [V PMS-04].
- Cursor semantics when a batch of readings arrives out of order are [U]; lean process by observed_at within the epoch.

## Acceptance

### PMS-20-AC1: Lower reading is flagged and not consumed (negative)

- **Given** a last reading of 10,000 h
- **When** 9,800 arrives
- **Then** it is flagged needs review, the PM cursor does not consume it, and no cycle is generated until it is resolved

### PMS-20-AC2: Rollover continues the math

- **Given** a meter with rollover at 99,999 resolved as rollover
- **When** the next reading 120 arrives
- **Then** the cumulative value 100,120 is used and the PM interval math continues without a gap

### PMS-20-AC3: Replaced meter does not trigger from zero

- **Given** a meter replacement event with a new epoch starting at 0
- **When** the first reading 0 and then 5 arrive
- **Then** no spurious cycle is created, the old series stays visible, and the PM baseline is carried by the explicit event

### PMS-20-AC4: Backdated correction and imported readings

- **Given** a CSV import of readings and a later addendum that corrects one reading
- **When** both are processed
- **Then** imported readings count, the original stays visible, the trigger re-evaluates, and the correction is audited in the existing meter audit

### PMS-20-AC5: Duplicate and outlier

- **Given** the same API reading (same source_ref) posted twice and a reading ten times the typical delta
- **When** both are submitted
- **Then** one reading is stored, the outlier is flagged and stored, and it is not consumed until resolved

### PMS-20-AC6: Scope and isolation

- **Given** meters at Site A and Site B and a user with view at Site A only
- **When** the user opens the panel and requests the Site B meter id
- **Then** the Site B id answers 404 and organization B readings are never returned

## Out of scope here

Live sensor condition triggers (PMS-06); unit conversion.

## Open questions

- Out-of-order batch processing (lean by observed_at within epoch).

## Test notes

backend: cursor, epochs, rate window. integration: meters isolation extended. api: 404.

## Resolution (Run 4)

- Evidence: Run 4 round R4 (R4a backend, R4c gaps, R4b frontend; the R4 commit) on branch feature/20261104-wrenchwell-run4. Meter readings consumed by PM triggers through a per-org cursor: lower readings flagged and not consumed, rollover continues the math, a replaced meter never triggers from zero (baseline carried into the new epoch), backdated corrections re-evaluate, imported readings count, duplicates by source_ref stored once, outliers (more than outlier_delta_factor times the typical rise) stored with the new 'outlier' flag and not consumed until resolved (fork K75, M050), scope and isolation. Tests: PmMeterTests PMS20_AC1-AC6, PmR4GapTests PMS20_AC5 x3, MeterOutlierSiblingTests; vitest pm-r4b (flagged count on the forecast panel).
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).
