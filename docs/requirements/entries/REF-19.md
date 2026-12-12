---
id: REF-19
title: "Annualizing method (leak_rate_annualized)"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R2"
status: Resolved
source: "F5 file row REF-19; grounding G2 (REF-19)"
tag: PARTIAL
decisions: ["RR7", "RR8", "RR3", "RR5", "RR4"]
owner-overlap: "REF-18 (exactness and storage), REF-12 (exempt codes), REF-20 (the other method), REF-21 (method per site), REF-23 (states and screens, R3), REF-24 (restatement, R3), REF-25 (shadow of this class, R3), REF-26 (shipped vectors, R3)"
screens: ["Add refrigerant (result strip)", "Transaction detail (four steps)"]
components: ["LeakRateAnnualizedV1 (leak_rate_annualized v1)", "parameter sets refrigerant.<rule>.<category>.annualizing", "LeakRateObserver (IRefrigerantTransactionObserver)", "LeakRateInputBuilder", "calculation event limit_exceeded"]
---

# REF-19 - Annualizing method

## Requirement

Per S84 84.102 "Leak rate" (1): Step 1, pounds added to return the appliance to full charge (one addition, or several related to the same leak), divided by full charge. Step 2, the shorter of the days since the last day refrigerant was added or 365, divided by 365. Step 3, Step 1 divided by Step 2. Step 4, times 100. For the first use after Jan 1, 2026 the days count is 365. Additions on the same appliance and the same service event are summed. Zero days since the last addition (two events on one day) gives "needs review", not a number and not an assumed one day.

Priority (F5 file): Must (Pack-1)

Source (F5 file): S84 84.102 "Leak rate"; S84 84.106(b)(1); SME:CL

Open question (F5 file): How "related to the same leak" is decided; same-day events (Q10, Q11)

## Grounding

Tag: PARTIAL. A core `ratio_annualized` v1 exists but is a different formula (`Calculations.cs:22-54`: `quantity_added / charge x 365 / days(period_start, period_end) x 100` over two caller dates; days <= 0 throws). Released versions are immutable (D2), so it is never edited or reused; a new name `leak_rate_annualized` v1 is added.

- F5-REF-19-1: the divisor is `min(days since the last addition, 365)` derived from the prior series and the first-use rule; several related additions are summed by a person-entered group reference (the Q10 answer is open; the default is one addition per run).
- F5-REF-19-2: same-day events must return `state = needs_review` and no number. The existing calculation throws, which would be a 422 that drops the entry (REF-10 principle: recording is never blocked). With `Required: false` inputs and a returned state the run is stored and the audit trail exists.
- F5-REF-19-3: the acceptance values become golden vectors, labelled draft until a practitioner reviews them (REF-26).
- The runner passes ALL prior current runs of the series when the parameter set declares no `window_days` (`CalculationServices.cs:617-625`); the class reads the prior inputs (dates, pounds, reasons, group references) and ignores voided priors.

## Design

Spec section 2.6, "leak_rate_annualized v1". In words:
- Step 1: `S / C`, where S is this addition plus the non-voided priors of the same service event group (a prior whose own `service_event_ref` equals this run's, or whose `transaction_id` equals it), and C is the full charge as of the addition date (attribute `ref_full_charge`, exact decimal text).
- Step 2: `D / 365` where D is the days since the last addition not in the group, dated on or after `first_use_date`, capped at `days_per_year`; with no such prior (first use) D is `days_per_year`. An exempt prior resets the count unless the content flag says otherwise (default resets, unverified).
- Step 3 and 4: `Step1 / Step2` and times 100. The stored decimals are scale 12; the display rate is rounded by the set's `rounding_mode` and `rounding_scale`.
- Same day (days = 0): `needs_review` / `same_day_addition`, no rate. A negative count (prior later by date than an earlier-ordered run): `needs_review` / `out_of_order`.
- The decision "exceeds" is exact: `S x days_per_year x 100 > limit x C x days` (REF-18); equal is "does not exceed".
- The screen suggests "treat as one service event" for a `same_day_addition`; a person confirms by a correction (REF-14) of the later row with `serviceEventRef` naming the first row's id. Only the last row of a group carries the combined rate; the earlier rows keep their stand-alone results (spec risk 5).
- Parameter sets: `refrigerant.<rule>.<category>.annualizing` (limit where the pack ships one: comfort cooling 10 and commercial refrigeration 20 percent, the figures the F5 file cites, `unverified`), `refrigerant.undetermined.annualizing` (no limit). Used only when the site method is annualizing.
- Late (back-dated) entries post a run at their own occurred time; the runner queues the recompute of later runs (PEN-09), which restates them in occurred-at order.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette Landry [SME]: two additions in one day for the same leak (a top-off at 8 am, another at 3 pm) would divide by zero days; "needs review" is right and the screen should suggest treating them as one service event and let a person confirm [INF].
- Anil Raman [SME]: use the site-local date of the event, not the day the job ran [INF].

## Acceptance

### REF-19-AC1: 60 days since the last addition, 15 lb added gives 91.25 percent (source acceptance)
- **Given** Alpha, appliance RTU-12 circuit A (comfort cooling, rule set 84.106, full charge 100.000 lb from 2027-01-01), site method annualizing, approved set `refrigerant.84_106.comfort_cooling.annualizing` (limit 10), a posted `leak_service` addition of 3.0000 lb on 2027-01-01
- **When** Dana Okafor posts a `leak_service` addition of 15.0000 lb on 2027-03-02 (60 days later)
- **Then** the run stores `step1_ratio` 0.150000000000, `step2_year_fraction` 0.164383561644, `step4_percent` 91.250000000000, `rate_percent` 91.25, `days_used` 60, `state` `exceeds` (`exceeds_flag` 1, event emitted once)

### REF-19-AC2: 400 days since the last addition is capped at 365 and gives 10.00 percent
- **Given** the same appliance with a prior addition of 3.0000 lb on 2026-02-01
- **When** Dana posts 10.0000 lb on 2027-03-08 (400 days later)
- **Then** `days_since_last_addition` is 400, `days_used` is 365, `rate_percent` 10.00, `rate_percent_exact` 10.000000000000, `state` `does_not_exceed` (10.00 is not strictly greater than the limit 10)

### REF-19-AC3: first use, no prior addition, uses 365 days
- **Given** an appliance with no earlier addition on or after 2026-01-01
- **When** Dana posts 6.0000 lb on 2027-05-10
- **Then** `days_since_last_addition` is blank, `days_used` is 365, `rate_percent` is 6.00 and `does_not_exceed`; an addition dated 2025-12-20 gives `not_required` / `before_effective_date` and no rate

### REF-19-AC4: two additions on one day need review; a person confirms one service event (source edge case)
- **Given** a prior addition on 2027-04-02, charge 100.000 lb, a first addition of 5.0000 lb on 2027-06-01 at 08:00 site-local (60 days later, rate 30.42 percent: 5 x 36500 / (100 x 60) = 30.4166...) and a second of 4.0000 lb the same day at 15:00
- **When** Dana posts the second, then corrects it with `serviceEventRef` equal to the first row's id and the reason "Same leak, top-off after lunch"
- **Then** the second run is `needs_review` / `same_day_addition` with no `rate_percent` and no event; after the correction the new run has `added_total_pounds` 9.0000, `days_used` 60, `rate_percent` 54.75 and `exceeds`; the first row's run is unchanged at 30.42

### REF-19-AC5: an exempt prior resets the day count by default and not when the content says so
- **Given** `leak_service` 4.0000 lb on 2027-01-01, `new_installation` 20.0000 lb on 2027-05-01 (exempt), charge 100.000 lb, `exempt_resets_day_count` true
- **When** Dana posts `leak_service` 3.0000 lb on 2027-05-31, and the golden vector with `exempt_resets_day_count` false runs the same inputs
- **Then** the stored run has `days_used` 30 and `rate_percent` 36.50 (3 x 36500 / (100 x 30)) and names its parameter set version; the vector with the flag false gives `days_used` 150 and `rate_percent` 7.30

### REF-19-AC6: a back-dated entry restates later runs in occurred-at order
- **Given** additions of 5.0000 lb on 2027-02-01 (first use, 5.00 percent) and 4.0000 lb on 2027-03-01 (28 days, 52.14 percent), charge 100.000 lb
- **When** Dana enters a late addition of 6.0000 lb dated 2027-02-15 (14 days after the first)
- **Then** the new run is 156.43 percent; after the recompute job the 2027-03-01 run is superseded by a run with 14 days and 104.29 percent, the old run stays readable with its replacement, and the 2027-02-01 run is unchanged

### REF-19-AC7: unknown inputs are result states, not errors (negative)
- **Given** an appliance with no full charge on the date, one with no category, one with rule set `undetermined` and one whose set has no limit loaded
- **When** Dana posts a `leak_service` addition on each
- **Then** each row is saved and each run is `unknown` with `state_reason` `full_charge_missing`, `category_missing`, `rule_set_missing`, `limit_not_loaded` respectively, no rate, no event; a charge of 0.000 gives `unknown` / `full_charge_not_positive`

### REF-19-AC8: the method is the site's method and is never mixed
- **Given** site Depot North with method annualizing and site Depot South with method rolling average, and an appliance at each
- **When** Dana posts an addition at each
- **Then** Depot North stores a `leak_rate_annualized` run and Depot South a `leak_rate_rolling` run; no appliance has runs of both names; a site with no method posts no run and writes `refrigerant.rate.not_run` (`method_not_chosen`)

### REF-19-AC9: replay, concurrency, isolation, non-person
- **Given** one post request with `Idempotency-Key` K8, two simultaneous additions on one appliance dated the same day, Tess Whitfield (Bravo) and an import-source actor
- **When** K8 is sent five times, the two additions race, Tess calls the calculation read for Alpha's run and the import actor posts
- **Then** the five sends give one row and one run; the second concurrent addition sees the first as a prior and is `needs_review` (never both "first use"); Tess gets 404 (same body as unknown); the import actor's calculation is refused (K507); negative controls NC1 (Dana reads, 200) and NC2 (Dana posts, 201)

## Deferred

How related additions are decided in the source (Q10) is a practitioner question; this row ships the person-entered group reference. The shadow annualizing result when the site uses rolling is R3 (REF-25). The method change workflow is REF-22 (Could, deferred).
