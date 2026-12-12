---
id: PMS-07
title: "Several triggers per PM"
module: "Preventive maintenance (PMS)"
priority: Should
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/grounding_B1.md section 2 row PMS-07; Addendum Run 4 D5, D7, D9, D10"
parent: "PMS-07 (Module B). Round R2."
decisions: ["Addendum D9", "Addendum D5", "Addendum D3", "Addendum D10"]
owner-overlap: "PMS-02 calendar, PMS-04 meter and PMS-05 event triggers (R4), PMS-03 hard maximum as implicit trigger, PMS-10 generation (R3)"
screens: ["scr-pm-form", "scr-pm-detail"]
components: []
---

# PMS-07 - Several triggers per PM

## Requirement

Full source text: "A PM may carry several triggers; the first one reached creates the work order."

Screens: scr-pm-form (triggers panel, add and remove trigger), scr-pm-detail (which trigger fired for each cycle). Permission area: scheduling (scheduling.edit). Events: `scheduling.pmtrigger.added`, `.edited`, `.removed`.

REUSE: the pm_trigger polymorphic kind column and its calendar rows from PMS-02; pm_cycle uniqueness (D3). NET-NEW: OR semantics across triggers of one PM (R2 builds the model, evaluation and the calendar side; meter and event evaluators arrive in R4), a `fired_by` list on pm_cycle recording each trigger reached, re-basing of the other triggers after completion, removal affecting future cycles only. The hard maximum (PMS-03) is an implicit extra trigger.

Decision (D9): whichever trigger is reached first creates the cycle; the others re-base on completion (all triggers reset per their mode: calendar fixed keeps its anchor, meter resets its baseline). At most one open order per instance per cycle; a second trigger reached while the order is open does not create another order (D10). Mixing event with calendar triggers is allowed.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: "90 days or 2,000 hours, whichever first" is the normal real-world PM [V grounding_B1 PMS-07].
- Anil Raman [SME]: record which trigger fired so intervals can be tuned later [INF].
- Which baselines reset after completion: recommend all (consistent with practice), to confirm with Marcus [U].
- Roles/audit: RS as PMS-01.

## Acceptance

### PMS-07-AC1: First trigger reached creates the one order

- **Given** a PM with a calendar trigger of 90 days and a meter trigger of 2,000 hours
- **When** the meter is reached on day 60 (R4 evaluator; the cycle logic is exercised in R2 with a stub trigger)
- **Then** one cycle and one order exist, `fired_by` names the meter trigger, and the calendar trigger resets on completion

### PMS-07-AC2: Both reached the same day

- **Given** both triggers reached on the same site-local date
- **When** generation evaluates
- **Then** exactly one order is created and `fired_by` lists both

### PMS-07-AC3: Second trigger while the order is open creates nothing

- **Given** an open order for the current cycle
- **When** the other trigger is reached
- **Then** no second order is created, the cycle shows the second trigger as also reached, and no duplicate row exists in pm_cycle

### PMS-07-AC4: Removing a trigger affects future cycles only

- **Given** a PM with two triggers and an open order fired by the second
- **When** a user with scheduling.edit removes the second trigger
- **Then** `scheduling.pmtrigger.removed` is audited, the open order and its cycle record are unchanged, and the next cycle uses only the remaining trigger

### PMS-07-AC5: Last trigger cannot be removed (negative)

- **Given** a PM with one trigger
- **When** the user removes it
- **Then** the removal is refused ("a PM needs at least one trigger") and nothing changes

### PMS-07-AC6: Hard maximum acts as a trigger on a regulated PM

- **Given** a regulated PM with a meter trigger not reached
- **When** the calendar maximum date arrives
- **Then** the cycle is created with `fired_by` hard maximum, and a user without scheduling.edit or a user of organization B cannot add or remove triggers (403 and 404)

## Out of scope here

Meter and event evaluators (R4); condition triggers (PMS-06 later, seam only); consolidation of different PMs (PMS-08).

## Open questions

- Which baselines reset after completion (lean all).

## Test notes

unit: first-reached logic with fake clock and stub meter. integration: duplicate sweep, isolation. e2e: add a second trigger on scr-pm-form.

## Progress note (Run 4 R2)

- Built in R2 (commits 49fcf81, 2106713 and the R2b commit): AC4, AC5 built and tested; AC1/AC2/AC6 as PmCalendar rules (earliest trigger wins, fired-by list, hard maximum as a trigger).
- Remaining: AC1-AC3 as real cycles and orders need the R3 generator. The entry stays Open until then (fork K31).

## Progress note (Run 4 R3)

- R3 proves at generation: the first trigger reached creates the one cycle and order, fired_by recorded, a second firing while the order is open creates nothing (PmGenerationTests PMS07_AC1). Remaining: AC1 with a real meter trigger needs the R4 meter evaluator. Stays Open.

## Resolution (Run 4)

- Evidence: Run 4 round R4 (R4a backend, R4c gaps, R4b frontend; the R4 commit) on branch feature/20261104-wrenchwell-run4. R2/R3 built the cycle rules and orders; R4 adds AC1 with a real meter trigger (first reached creates the one order, fired_by names the meter, calendar re-bases on completion). Tests: PmMeterTests PMS07_AC1, PmGenerationTests PMS07_AC1.
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).
