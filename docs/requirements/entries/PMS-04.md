---
id: PMS-04
title: "Meter trigger and forecast"
module: "Preventive maintenance (PMS)"
priority: Must
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/grounding_B1.md row PMS-04 and Q4, Q5; grounding_A.md section 3; Addendum v1 D3, D7, D10"
parent: "PMS-04 (Module B). Evidence PR03 4.7. Round R4."
decisions: ["Addendum D3", "Addendum D5", "Addendum D7", "Addendum D10", "DB5", "DI4"]
owner-overlap: "PMS-20 (readings), PMS-03 (calendar max overlay), PMS-07 (several triggers), PMS-10 (generation), PMS-17 (forecast demand)"
screens: ["scr-pm-form", "scr-pm-meter-forecast", "scr-pm-detail"]
components: []
---

# PMS-04 - Meter trigger and forecast

## Requirement

Full source text: "Meter trigger: due when a reading reaches the last value plus the interval. The next due date is a forecast from average usage and is labeled as a forecast wherever shown; it never replaces a due date (PR03 4.7)."

Screens: scr-pm-form (meter trigger editor), scr-pm-meter-forecast (usage rate and forecast, panel inside scr-pm-detail), scr-pm-detail. Permission area: scheduling (scheduling.edit to define; scheduling.view to read).

REUSE: Meters module (`MeterReadingService.CurrentAsync` gives Value, LifetimeValue, ObservedAt; epochs and units) and the generation job. NET-NEW: the trigger kind `meter` in `pm_trigger`, a sweep over accepted readings since a per-trigger cursor (no change to the Meters write path, D7), the usage-rate estimate, and meter cycle keys.

Decision (D7, D3): due at last-completion reading plus interval, counted from the ACTUAL reading by default (option: from the due value). The cycle key is the target meter value, so repeated readings above target in the same cycle create exactly one order. Suppress while the current cycle's order is open (D10). The calendar hard maximum runs as an overlay: whichever is reached first makes the PM due (D5). The forecast date is deterministic arithmetic over a rolling average, labeled "Forecast" everywhere, and shows "not enough data" when history is thin; AI never computes it (DI4). Audit: `scheduling.pmcycle.generated` records the reading id that caused it; `scheduling.pmtrigger.added/edited/removed` for the trigger.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Anil Raman [SME]: count from the actual reading to avoid drift; the forecast is a planning aid only [V].
- Marcus Delacroix [SME]: the planner needs a forecast date to book people; label it clearly [V].
- Walter Fontaine [SME]: the calendar maximum still applies to meter-triggered regulated PMs [V PMS-03].
- Fixed versus floating for meters is [U]; lean floating-from-actual with a fixed option.

## Acceptance

### PMS-04-AC1: Reached once

- **Given** interval 5,000 h and last completion at 12,000
- **When** readings 17,000, 17,010 and 17,020 arrive in the same cycle
- **Then** exactly one order is generated and the audit names the first reading

### PMS-04-AC2: Forecast is labeled and never the due test

- **Given** average usage of 40 h per week and 400 h to go
- **When** the planner opens scr-pm-meter-forecast
- **Then** the date shows as "Forecast: <date> (from average usage)" in the site zone, due status depends only on the reading, and with fewer readings than the rule minimum it shows "not enough data"

### PMS-04-AC3: Calendar maximum overlay

- **Given** a regulated meter PM whose meter interval is not reached
- **When** the calendar maximum date arrives
- **Then** the PM becomes due and an order is generated

### PMS-04-AC4: Replaced meter and open-order suppression (negative)

- **Given** a meter replaced during the cycle, and an open order for the current cycle
- **When** reading 0 arrives, then reading 17,500 arrives
- **Then** no spurious order from reading 0 and no second order while the cycle's order is open

### PMS-04-AC5: Backdated correction re-evaluates

- **Given** a correction addendum that moves a reading across the target
- **When** the sweep runs
- **Then** the trigger is re-evaluated once with the correction audited and no duplicate order

### PMS-04-AC6: Isolation

- **Given** meter PMs in two sites and organizations
- **When** a user with scheduling.view at Site A requests a Site B instance
- **Then** it answers 404 and no cross-organization reading is read by the sweep

## Out of scope here

Condition (sensor) triggers PMS-06.

## Open questions

- Fixed versus floating default for meter PMs.

## Test notes

backend: cursor, cycle key = target value, overlay. integration: fake clock, epochs.

## Resolution (Run 4)

- Evidence: Run 4 round R4 (R4a backend, R4c gaps, R4b frontend; the R4 commit) on branch feature/20261104-wrenchwell-run4. Meter trigger evaluated in the sweep (reached once, cursor and restart safe), forecast panel on the PM detail labelled Forecast from the rolling usage rate (never the due test; Not enough data), calendar hard maximum overlay, replaced meter and open-order suppression, backdated correction re-evaluation, isolation. Tests: PmMeterTests PMS04_AC1-AC6; vitest pm-r4b; E2E run4-r4 (forecast panel desktop and 320 px).
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).
