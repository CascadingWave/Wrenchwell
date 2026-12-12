---
id: REF-13
title: "Seasonal variance check"
module: "Pack C Refrigerant (REF)"
priority: Should
phase: run14
slice: "F5"
round: "R2"
status: Resolved
source: "F5 file row REF-13; grounding G2 (REF-13)"
tag: NET-NEW
decisions: ["RR5", "RR7", "RR4"]
owner-overlap: "REF-12 (reason codes, this round), REF-09 (recover rows, R1), REF-19/REF-20 (the effective code feeds the exemption), REF-23 (R3 shows the result), REF-28 (purge exclusion, deferred)"
screens: ["Add refrigerant (seasonal confirmation)", "Transaction detail (seasonal check result)"]
components: ["seasonal_variance_check v1 (ICalculation, series)", "refrigerant_transaction (requested reason_code; effective code in the run input)", "parameter set refrigerant.seasonal (window_months)", "refrigerant.transaction.season_downgraded"]
---

# REF-13 - Seasonal variance check

## Requirement

For an addition coded seasonal variance, the code checks that the quantity is at most the amount removed in the prior seasonal removal and that both fall within one consecutive 12-month period. The person confirms the removal was due to a change in season. The record states that the owner uses the flexibility and the amounts removed and added. A failed check blocks the code (the addition is then treated as leak service), not the entry.

Priority (F5 file): Should (Pack-1)

Source (F5 file): S84 84.102; S84 84.106(l)(12); SME:CL

Open question (F5 file): Does a seasonal removal count as loss? (Q10)

## Grounding

Tag: NET-NEW (small). Nothing built compares removed and added amounts within a period (found by seasonal / removed-added over `Modules.*`).

- The check is arithmetic on regulated records and must not use floats; it belongs in the Calculations module as a registered calculation so it is stored, versioned, replayable and exempt from rules and AI, like the leak rate (F5-REF-13-1). A check in a service outside that assembly would also escape the float scan.
- The series engine hands the calculation the prior current runs of the series (`CalculationServices.cs:617-625`); a removal posts a run too, so the check reads removals as priors and stays pure (replay needs no query). Reversal supersedes a run and drops it from the priors.
- The twelve months is `window_months` in a parameter set (a literal 12 in code would be a number from the source, REF-02); month arithmetic is `DateOnly.AddMonths` on site-local dates.
- "A failed check blocks the code" (F5-REF-13-2): the entry keeps the requested code on the row (`reason_code`) and the leak-rate run is given the effective code `leak_service` (run input `reason_code`, with `reason_code_requested` kept beside it); the append-only row stores no result.

## Design

- `seasonal_variance_check` v1: inputs `movement` (`removal`, `addition`), `pounds` (scale 4), `movement_date`, `confirmed_season_change`, `voided`, `transaction_id`; parameter `window_months`; results `state` (`recorded`, `pass`, `check_failed`), `state_reason` (`season_change_not_confirmed`, `no_prior_removal`, `outside_period`, `exceeds_removed`), `removed_pounds`, `removal_date`, `available_pounds`, `margin_pounds`, `period_end_exclusive`. Series key `appliance:<asset id>`, calculation name distinct from the leak-rate series so priors do not mix.
- Candidate removal: the latest non-voided prior removal dated on or before the addition; available = its pounds minus the pounds of passed seasonal additions since it. Inside the period when `movement_date < removal.date.AddMonths(window_months)` (the 12-month period starting on the removal date ends the day before the anniversary).
- Runs for: a removal coded `seasonal_removal` (state `recorded`), its reversal (voided), and an addition requested as `seasonal_variance`. The shipped set `refrigerant.seasonal` is a DRAFT until a different person approves it; with no approved set the check cannot run and the code is downgraded with reason `check_unavailable` (conservative; audited).
- Effective code: pass keeps `seasonal_variance` (the leak-rate run then follows the exempt list); any other outcome gives the leak-rate run `reason_code = leak_service` and `reason_code_requested = seasonal_variance`, writes `refrigerant.transaction.season_downgraded` and the entry is saved. The record shows the owner's statement and the amounts removed and added from the run (REF-09 detail view).
- Q10 working default: a removal is never netted from the rate; recorded as an open question.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette Landry [SME]: owners use the flexibility honestly most of the time; the check must be quiet when it passes and plain when it fails, and never block the tech standing at the unit [INF].
- Walter Fontaine [SME]: the confirmation that the removal was due to a change in season is a person's statement and must be stored with the person, date and the amounts [INF].

## Acceptance

### REF-13-AC1: 10 lb removed, 12 lb added fails; 9 lb passes (source acceptance)
- **Given** Alpha, appliance WALKIN-3 circuit 1, an approved parameter set `refrigerant.seasonal` with `window_months` 12, Dana Okafor
- **When** Dana posts a removal of 10.0000 lb coded `seasonal_removal` on 2027-11-01, then an addition of 12.0000 lb coded `seasonal_variance` with the season-change confirmation on 2028-03-01, and a second appliance with the same removal and an addition of 9.0000 lb
- **Then** the 12 lb run is `check_failed` / `exceeds_removed` with `margin_pounds` -2.0000, the row saves with `reason_code` seasonal_variance and its leak-rate run carries `reason_code` leak_service and `reason_code_requested` seasonal_variance, and the leak-rate calculation runs as a leak service; the 9 lb run is `pass` with margin 1.0000 and the leak-rate run is `not_required` (exempt); `refrigerant.transaction.season_downgraded` is written once for the first only

### REF-13-AC2: the 12-month period edge
- **Given** a seasonal removal of 10.0000 lb on 2026-03-01
- **When** a seasonal addition of 5.0000 lb is posted on 2027-02-28 and another on 2027-03-01 (separate appliances with the same removal date)
- **Then** the first passes (inside the period), the second is `check_failed` / `outside_period`, and the entry is saved in both cases

### REF-13-AC3: confirmation is required and a consumed removal is not reused
- **Given** a seasonal removal of 10.0000 lb on 2027-11-01 and a passed seasonal addition of 6.0000 lb on 2028-01-10
- **When** Dana posts a seasonal addition of 5.0000 lb on 2028-02-01 with the confirmation, and another of 3.0000 lb without it
- **Then** the first is `check_failed` / `exceeds_removed` (available 4.0000 lb), the second is `check_failed` / `season_change_not_confirmed`; both rows are saved as leak service

### REF-13-AC4: reversal of the removal drops it from the check
- **Given** a seasonal removal of 10.0000 lb and a passed seasonal addition of 9.0000 lb
- **When** the removal is reversed with the reason "Entered on the wrong appliance" and a new seasonal addition of 1.0000 lb is posted
- **Then** the new addition is `check_failed` / `no_prior_removal`; the earlier passed seasonal run is restated by the recompute to `check_failed` (its candidate removal is gone) and the old run stays visible as superseded; the earlier transaction row is not edited (its effective code stays as posted), the detail screen shows "seasonal check restated, review the code", and the remedy is a recode by correction (REF-14)

### REF-13-AC5: check unavailable and non-person actors (negative)
- **Given** the parameter set `refrigerant.seasonal` still a draft, and an import-source actor
- **When** Dana posts a seasonal addition, and the import actor posts one
- **Then** Dana's row saves, its leak-rate run (if the leak-rate set is approved) carries `reason_code` leak_service, and `refrigerant.transaction.season_downgraded` is written with reason `check_unavailable`, and no seasonal run exists; the import actor is refused for the calculation (K507, `calculations.run.refused`) and no seasonal run exists

### REF-13-AC6: replay, concurrency and isolation
- **Given** a seasonal addition request with `Idempotency-Key` K3
- **When** it is sent five times, two seasonal additions are posted at once against the same removal, and Tess Whitfield (Bravo) posts against Alpha's appliance
- **Then** the five sends give one row, one seasonal run and one downgrade or pass result; the two concurrent additions are serialized by the appliance lock so the second sees the first's consumption; Tess gets 404 and nothing is written; negative control NC1 (Dana posts, 201)

## Deferred

Whether a seasonal removal counts as loss (Q10) and the purge exclusion (REF-28) are not built. The sum of several removals in one period is a practitioner question; the working default uses the latest removal.
