---
id: FDA-33
title: "Instrument used is recorded on reading steps"
module: "Pack D Food (FDA)"
priority: Should
phase: run15
slice: "F2"
round: "R7"
status: Resolved
source: "F2 file row FDA-33 (REG 117.40(f); SME:AR, RT; core gap CG6); grounding G5 (FDA-33)"
tag: PARTIAL
decisions: ["PD1", "PD32", "D4", "PEN-45"]
owner-overlap: "FDA-24 (R6, instrument register), FDA-28 and FDA-29 (R6, out of tolerance and impact list read these steps), FDA-31 (scan status)"
screens: ["work-orders/:id (reading step, instrument picker)"]
components: ["Work WorkOrderStepService.RecordAsync (instrumentChanged block)", "IAudienceNotifier", "notification type food_instrument_overdue_used"]
---

# FDA-33 - Instrument used is recorded on reading steps

## Requirement

**Instrument used is recorded.** Any checklist or inspection step that takes a reading can name the instrument used (scan or pick). An instrument that is overdue or out of service cannot be selected without a reason, and the reason is stored. Acceptance (F2): a reading step with an overdue instrument requires a reason and notifies the food safety role. Priority: Should (Pack-1). Source: 21 CFR 117.40(f); SME:AR, RT. Core gap CG6.

## Grounding

Tag: PARTIAL (mostly REUSE; CG6 is built). Re-verified on main 6bc2978c.

- Validation and reason: `Work/WorkOrderStepService.cs:226-243` (unknown or invisible asset 404; non-instrument 422 `not_a_measuring_instrument`; non-number step 422 `step_not_a_reading`; overdue, never or out of service needs 3+ characters, 422 `instrument_reason_required`). Audit `workorders.reading.instrument_named` only when instrument or reason changed (`:162-163,188-196`).
- No notice exists for an overdue instrument; the only consumer of the named instrument is the audit write.

## Design

- Inside the existing `instrumentChanged` block, after the audit row: when the food pack is on at the order's site and the status is `overdue` or `never`, or the asset is out of service, call `IAudienceNotifier.NotifyAudienceAsync("food_instrument_overdue_used", siteId, ..., "work_order_step", stepId, dedupeKey "food_instr_used:<stepId>:<instrumentId>")`.
- The typed reason is stored (existing) and not copied into the notice; the notice links the step. A notice failure is logged and swallowed (a reading is never blocked).
- No new column. A re-record of the same step writes neither audit row nor notice.

## SME lens notes

AI persona lenses, not experts; no compliance sign-off. Calibration lens (Anil Raman persona): without the instrument named on the record, the impact list is empty and gives false comfort, so the picker should default to scan [SME]. Floor lens (Rosalie Thibodeaux persona): the reason box must not stop a reading on a wet-glove shift beyond 3 characters [SME].

## Acceptance

### FDA-33-AC1: overdue instrument needs a reason and notifies
- **Given** Alpha Foods, site Plant 1, thermometer TH-114 overdue for calibration, a checklist number step "Cooler temperature", Tom Becker on the order, and Priya Nair holding the food safety role
- **When** Tom records 3.4 C naming TH-114 with reason "Spare unit, main one at vendor"
- **Then** the step stores the instrument and the reason, `workorders.reading.instrument_named` is audited once with `calibration_status overdue`, and Priya receives one in-app and email notice "food_instrument_overdue_used" linking the step

### FDA-33-AC2: missing reason, wrong asset, wrong step (negative)
- **Given** the same step and a second step of type check
- **When** Tom records the reading naming TH-114 with reason "ok", then names a conveyor asset that is not an instrument, then names TH-114 on the check step
- **Then** the three calls answer 422 `instrument_reason_required`, 422 `not_a_measuring_instrument` and 422 `step_not_a_reading`, and no notice is sent; naming Bravo's instrument (another organization) or an instrument at Plant 2 for a user scoped to Plant 1 answers 404 `Asset`, never 403; control: naming TH-114 as Tom works, 200

### FDA-33-AC3: replay sends one notice
- **Given** AC1 is done
- **When** Tom records the same value, instrument and reason again, five times, two at once
- **Then** one audit row and one notice exist in total; the reading is not recorded twice

## Resolution (Run 15 R7)
Resolved in the Run 15 R7 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R7 STOP IDLE); evidence: tests FDA33_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
