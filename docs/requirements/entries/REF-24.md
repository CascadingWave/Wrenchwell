---
id: REF-24
title: "Recalculation after a correction or a late entry, with restatement visible"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R3"
status: Resolved
source: "F5 file row REF-24 (PR03 4.6; WOM-42; PLT-22); grounding G2 (REF-24); Addendum RR7, RR11"
tag: REUSE
decisions: ["RR3", "RR7", "RR11", "RR5"]
owner-overlap: "REF-05 (R1: charge correction), REF-14 (R2: reversal), REF-36 (R4: clock effects of a corrected start), REF-69 (R7: accepted history triggers recompute), PEN-09 and PEN-17 (Run 9, built)"
screens: ["Appliance results history", "Transaction result panel", "Admin notification list"]
components: ["CalcRunService.RecomputeAsync (built)", "AttributeRecomputeJob (built)", "RestatementNoticeJob", "app.refrigerant_restatement", "GET /refrigerant/appliances/{id}/results"]
---

# REF-24 - Recalculation after a correction or a late entry, with restatement visible

## Requirement

When an input changes, results from that date forward are recomputed. The earlier result stays visible as "restated by", with who, when and why. Clock effects follow REF-36. A late-synced or late-entered addition recomputes in occurred-at order. An admin notification lists any appliance whose status changed.

Priority (F5 file): Must (Pack-1)

Source (F5 file): PR03 4.6; WOM-42; PLT-22; SME:CL, WF

Open question (F5 file): none

## Grounding

Tag: REUSE with small glue. The Run 9 recompute does the arithmetic work; R3 adds the readable restatement, the notice and the hand-off for exceedances found late.

- `RecomputeAsync` supersedes every later current run of the series in occurred-at order, reason "Recomputed after late entry <trigger>", audit `calculations.run.superseded` and `calculations.recompute.completed` (`CalculationServices.cs:527-562`); retries capped by `recompute_max_attempts`, failure audited (`:571-591`). The old run stays visible with `supersedes_run_id` and `superseded_by` (`CalcRunView`, `CalculationContracts.cs:209-213`).
- A full charge correction is the attribute path: `AttributeRecomputeJob` supersedes runs that read the corrected value and writes a `calc_recompute` addendum (`AttributeRecomputeJob.cs:15-23`).
- Idempotent recompute: request state plus the supersession unique key (`ux_calc_run_supersedes`, `RecomputeTriggerUnique`).

F5- findings:
- F5-REF-24-1: the admin notification is not built; `RestatementNoticeJob` compares old and new `state` per superseded pair.
- F5-REF-24-2: "rate as calculated that day and the restated one" (inspector) is a read model over `GET /calculations/runs?seriesKey=`; R3 adds the appliance view.
- F5-REF-24-3: a recompute-found exceedance is not auto-created (RR11); it is a candidate for a person (REF-36, REF-41). Content changes never restate silently (a run keeps its parameter set).

## Design

- Table `app.refrigerant_restatement` (append-only, one row per old and new run pair: states, exact rates, `status_changed`, trigger kind and ref); unique pair is the idempotency claim for the notice.
- Notice: when any pair has `status_changed`, notification type `ref_status_restated` to the configured admin roles listing every appliance whose state changed; audit `refrigerant.status.restated`.
- Candidate: a new `exceeds` run produced without a person posting and with no exceedance record for `exceedance:<appliance>:<root run id>` writes `refrigerant.exceedance.candidate_found` and a task item; nothing is created.
- Read: `GET /refrigerant/appliances/{id}/results?asCalculatedOn=` shows each run with old and new value, actor kind, time and reason; `includeSuperseded=true` lists the chain.
- Permissions: read `refrigerant.view`; the recompute is a system job; no person edits a result. Rules, AI and imports cannot trigger or alter a recompute.
- Audit as built plus `refrigerant.status.restated`. Reversal (REF-14) voids through `SupersedeAsync` (R2).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Priya (admin lens) [SME]: tell me which appliances flipped, in one list, once [INF].
- Walter (inspector lens) [SME]: show the November rate as calculated that day and the restated one, each with its date [INF].
- Anil (reliability lens) [SME]: a restated rate must never silently change last year's numbers [INF].

## Acceptance

### REF-24-AC1: a missed addition entered in October restates later results (source acceptance)
- **Given** appliance RTU-4 (full charge 100 lb, limit 10, annualizing), a posted addition of 8 lb on 5 Jun 2027 with result 8.00 percent, "does not exceed" (first use)
- **When** on 14 Oct 2027 Luis Ortega enters a late addition of 12 lb with occurred-at 10 Apr 2027 and the recompute runs
- **Then** the 10 Apr run is "exceeds" (12.00); the 5 Jun run is superseded by a new run with days since last addition 56 and rate 52.14, "exceeds"; the old 8.00 result is still listed as "restated by" with system job, time and reason; each restated result shows old and new value

### REF-24-AC2: admin notification lists appliances whose status changed
- **Given** the restatement above and a second appliance whose late entry changed no state
- **When** the notice job runs
- **Then** one notification lists RTU-4 ("does not exceed" to "exceeds") and not the second appliance; audit `refrigerant.status.restated` is written once

### REF-24-AC3: full charge correction restates and keeps old results (source acceptance of REF-05)
- **Given** charge 100 lb from 1 Jan 2027 and results computed with it
- **When** Hannah Pruitt (`refrigerant.edit`) corrects the 1 Jan value to 90 lb with a reason
- **Then** affected runs are superseded in occurred-at order, a `calc_recompute` addendum is written, old results stay visible, and `refrigerant_restatement` rows carry trigger kind `charge_correction`

### REF-24-AC4: exceedance found only by recompute is a candidate, not a record (RR11)
- **Given** the AC1 late entry with no person having posted the 10 Apr run in this request
- **When** the recompute produces the "exceeds" run
- **Then** no exceedance record, work order or clock is created; `refrigerant.exceedance.candidate_found` is written once and an admin task item names the appliance and the occurred date

### REF-24-AC5: replay and concurrency
- **Given** the pending recompute request for the late entry and two workers claiming it at once, then the same request replayed
- **When** the recompute runs
- **Then** each later run is superseded exactly once (unique key), `calculations.recompute.completed` is written once, one restatement row and one notification exist per pair, and a replay writes nothing

### REF-24-AC6: cross-organization and permission (negative)
- **Given** the restated series in Alpha, a Bravo administrator, and an Alpha user without `refrigerant.view`
- **When** each calls `GET /refrigerant/appliances/{RTU-4}/results?includeSuperseded=true`
- **Then** Bravo gets 404 with the same body as a missing id, the Alpha user without the permission gets 403, an Alpha user with `refrigerant.view` gets 200 (NC1, NC2); a rule or an AI session cannot supersede a run (403 `calculation_actor_not_allowed`)

## Deferred

Clock effects of a corrected start (moved date, late-discovered clock, not applicable) are REF-36 (R4). A re-run under a new algorithm version is not built (admin action, deferred).
