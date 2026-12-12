---
id: REF-20
title: "Rolling average method (leak_rate_rolling)"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R2"
status: Resolved
source: "F5 file row REF-20; grounding G2 (REF-20)"
tag: PARTIAL
decisions: ["RR7", "RR8", "RR13", "RR4", "RR5"]
owner-overlap: "REF-18 (exactness and storage), REF-12 (exempt codes in sums), REF-19 (the other method), REF-21 (method per site), REF-24 (restatement, R3), REF-25 (shadow, R3), REF-44 (follow-up test date supplies the window override, R4), REF-55 (chronic leakers read the same runs, R5), REF-69 (imported history, R7)"
screens: ["Add refrigerant (result strip)", "Transaction detail (window and included additions)"]
components: ["LeakRateRollingV1 (leak_rate_rolling v1)", "parameter sets refrigerant.<rule>.<category>.rolling", "IFollowUpTestDateSource (port, null in R2)", "LeakRateInputBuilder", "calculation event limit_exceeded"]
---

# REF-20 - Rolling average method

## Requirement

Per S84 84.102 "Leak rate" (2): Step 1, the sum of pounds added over the previous 365-day period, or since the last successful follow-up verification test that showed all identified leaks repaired if that period is shorter. Step 2, divide by full charge. Step 3, times 100. For the first use after Jan 1, 2026 the sum starts at Jan 1, 2026. Window edges are content parameters (does the window include the day of the current addition; does it include the follow-up test day); the working default includes the current addition and counts site-local dates.

Priority (F5 file): Must (Pack-1)

Source (F5 file): S84 84.102 "Leak rate" (2); S84 84.106(b)(2); SME:CL

Open question (F5 file): Window edges; "all identified leaks repaired" evidence (Q10, Q11)

## Grounding

Tag: PARTIAL (the series engine is REUSE; the window semantics are new).

- `RunningTotalV1` (`Calculations.cs:83-114`) is quantity plus the sum of the prior runs' quantities; the runner picks the priors in `window_days` using `DateTimeOffset` arithmetic, strictly after `occurred - window_days` (`CalculationServices.cs:617-625`; `CurrentSeriesAsync` :708-715; `After` :720). Priors' ids are stored in `prior_run_ids`, so a replay needs no query.
- F5-REF-20-1: the runner's window is a UTC instant window, not a site-local date window; across a daylight-saving change 365 x 24 hours differs from 365 calendar days by an hour at the edge, which flips the 366th-day case. Fix inside the class: the parameter set does NOT declare `window_days` (the runner then hands over all prior current runs), and the class applies the date window on the stored site-local `addition_date` inputs with the edge flags from parameters. No parameter of the leak-rate classes is named `window_days` (structural test).
- F5-REF-20-2: "since the last successful follow-up verification test" is an event from another record (REF-43, REF-44, R4). It arrives as the input `window_start_override`, assembled by the service from the verification record through the port `IFollowUpTestDateSource` (null in R2, implemented by R4); the class stays pure and replayable.
- F5-REF-20-3: the whole series is read when no window is declared (`ix_calc_run_series`, M084:154); an appliance has tens of additions, which is acceptable.

## Design

Spec section 2.6, "leak_rate_rolling v1". In words:
- Counted dates d: `addition_date - period_days < d <= addition_date` (the day exactly `period_days` before is outside by default; `window_includes_boundary_day` includes it), and `d >= first_use_date` (additions before it are not summed), and, when `window_start_override` is given, `d > override` (`>=` when `follow_up_day_included`). The lower bound is the latest of the three.
- Step 1 S = the current addition plus the non-voided prior additions in the window (all additions count, in any result state, because pounds were added; a prior whose reason is in `exempt_reasons` counts only when `exempt_counts_in_sum` is true, default true, unverified). Step 2 = S / C. Step 3 = Step 2 x 100. Same-day additions simply sum (no review state is needed in this method).
- Exact decision: `S x 100 > limit x C` (REF-18); stored `rate_percent_exact` at scale 12 and the display `rate_percent`; results also `added_total_pounds`, `window_start` (first counted date), `window_end`, `included_count`, `step1_sum`, `step2_ratio`, `step3_percent`; the included runs are the stored `prior_run_ids`.
- States and precedence as REF-18 (voided, exempt, before first use, rule set none, unknown charge, rule set, category, limit not loaded).
- Parameter sets `refrigerant.<rule>.<category>.rolling` (limit where shipped: comfort cooling 10, commercial refrigeration 20 percent, `unverified`) and `refrigerant.undetermined.rolling`; used only when the site method is rolling average.
- Imported history (REF-69) enters the series only after a person accepts it and the acceptance enqueues the recompute (R7).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette Landry [SME]: a real week has an addition 366 days ago and one 364 days ago; the edge must be a visible parameter and never a surprise, and the screen lists which additions were counted [INF].
- Anil Raman [SME]: two sites in different time zones and a daylight-saving change must not move an addition across the edge; dates, not hours [INF].
- Walter Fontaine [SME]: the rate for a given date must be reproducible from the stored included runs; the list of counted additions is stored with the result [INF].

## Acceptance

### REF-20-AC1: 6, 8 and 7 lb gives 21.00 percent over a 20 percent limit (source acceptance)
- **Given** Alpha, appliance WALKIN-3 circuit 1 (commercial refrigeration, rule set 84.106, full charge 100.000 lb from 2026-01-01), site method rolling average, approved set `refrigerant.84_106.commercial_refrigeration.rolling` (limit 20), `leak_service` additions of 6.0000 lb on 2026-08-05 (300 days before) and 8.0000 lb on 2027-02-21 (100 days before)
- **When** Dana Okafor posts 7.0000 lb on 2027-06-01
- **Then** the run stores `added_total_pounds` 21.0000, `included_count` 3, `rate_percent` 21.00, `rate_percent_exact` 21.000000000000, `state` `exceeds`, `exceeds_flag` 1, `calc.limit_exceeded` emitted once, and `prior_run_ids` names the two earlier runs

### REF-20-AC2: an addition 366 days ago is outside, 364 is inside, 365 follows the content flag (DST edge)
- **Given** site time zone America/Chicago (daylight time begins 2027-03-14), charge 100.000 lb, additions of 1.0000 lb dated 2026-03-17, 2026-03-16 and 2026-03-15
- **When** Dana posts 1.0000 lb dated 2027-03-16
- **Then** with the set's `window_includes_boundary_day` false the sum is 2.0000 lb (2026-03-17 is 364 days before and counted; 2026-03-16 is 365 and 2026-03-15 is 366, both outside) and the rate is 2.00; with the flag true in a later approved set version the same history gives 3.0000 lb and 3.00; the calculation never uses hours, so the daylight-saving change moves nothing

### REF-20-AC3: since the last successful follow-up test, when that is shorter
- **Given** charge 100.000 lb, additions of 5.0000 lb on 2027-01-15, 4.0000 lb on 2027-02-10, 3.0000 lb on 2027-02-20, and a test double of `IFollowUpTestDateSource` returning 2027-02-10
- **When** Dana posts 2.0000 lb on 2027-03-20, with `follow_up_day_included` false and, in a second run of the vector, true
- **Then** the first sum is 5.0000 lb (3 + 2; additions on or before the test day are outside) and 5.00 percent; with the flag true the sum is 9.0000 lb and 9.00 percent; `window_start` is stored; with the port returning null (R2 default) the whole 365-day window applies

### REF-20-AC4: the sum starts at the first-use date
- **Given** `first_use_date` 2026-01-01, charge 100.000 lb, an addition of 5.0000 lb on 2025-12-20
- **When** Dana posts 4.0000 lb on 2026-01-05
- **Then** the sum is 4.0000 lb and the rate 4.00; the 2025 addition is not summed and the window start is stored as 2026-01-01

### REF-20-AC5: same-day additions sum and exempt priors follow the content flag
- **Given** charge 100.000 lb, `new_installation` 30.0000 lb on 2027-02-01 (exempt, counted by default), a `leak_service` addition of 5.0000 lb on 2027-06-01 at 08:00
- **When** Dana posts 4.0000 lb on 2027-06-01 at 15:00
- **Then** the second run is not `needs_review`; its sum is 39.0000 lb (30 + 5 + 4) and 39.00 percent with the default flag; with `exempt_counts_in_sum` false in the approved set the sum is 9.0000 lb and 9.00 percent

### REF-20-AC6: unknown inputs and equal to the limit (negative)
- **Given** an appliance with no full charge on the date and another with charge 100.000 lb and an addition of exactly 20.0000 lb against limit 20
- **When** Dana posts a `leak_service` addition on each
- **Then** the first is `unknown` / `full_charge_missing` with no rate and no event; the second is `does_not_exceed` (`exceeds_flag` 0, equal is not over) with `rate_percent` 20.00

### REF-20-AC7: reversal drops an addition from later sums
- **Given** additions of 5.0000 lb on 2027-01-01, 4.0000 lb on 2027-02-01 and 3.0000 lb on 2027-03-01 (runs 5.00, 9.00, 12.00 percent, charge 100.000 lb)
- **When** the 2027-01-01 row is reversed with the reason "Wrong appliance"
- **Then** after the recompute the later runs are 4.00 and 7.00 percent, the old runs stay readable, and the reversed row's run is superseded with `voided` true and shows `not_required` / `voided_by_reversal`

### REF-20-AC8: replay, concurrency, isolation, non-person
- **Given** one post request with `Idempotency-Key` K9, two simultaneous additions on one appliance, Tess Whitfield (Bravo) and an API-key actor
- **When** K9 is sent five times, the two additions race, Tess reads Alpha's calculation and the API-key actor posts
- **Then** the five sends give one row and one run; both concurrent runs see each other as priors in occurred-at order (the later one sums both); Tess gets 404 (same body as unknown); the API-key calculation is refused (K507) with an audited refusal; negative controls NC1 (Dana reads, 200) and NC2 (Dana posts, 201)

## Deferred

The follow-up test date source (REF-44) and the recompute when a passing test is recorded are R4; until then the override is null. The informational "as of" and "what if" rates are REF-27 (Could, deferred). Chronic-leaker annual sums (REF-55, R5) read the same runs and add no second arithmetic.
