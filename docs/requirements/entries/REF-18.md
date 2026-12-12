---
id: REF-18
title: "Calculation is code, exact and stored"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R2"
status: Resolved
source: "F5 file row REF-18; grounding G2 (REF-18, REF-23 notes F5-REF-23-1 to 3)"
tag: PARTIAL
decisions: ["RR7", "RR4", "RR9", "RR10", "RR29", "Run 9 D2, D3 (Module K)"]
owner-overlap: "REF-19, REF-20 (the two classes), REF-23 (result states and exceedance consumer, R3), REF-24 (restatement, R3), REF-25 (shadow classes, R3), REF-26 (shipped test set, R3), REF-70 (AI limits, R7), AIF-05, DI4, PR03 7.9"
screens: ["Transaction detail (arithmetic, inputs, parameter set)", "Calculation parameter approval (existing screen, filtered)"]
components: ["LeakRateAnnualizedV1, LeakRateRollingV1, SeasonalVarianceCheckV1 (Wrenchwell.Modules.Calculations)", "LeakRateMath (internal helper)", "manifest key calculation_parameter_sets and CalculationParameterSetsMaterializer", "float structural scan extension", "GET /refrigerant/transactions/{id}/calculation", "POST /calculations/runs/{id}/replay (existing)"]
---

# REF-18 - Calculation is code, exact and stored

## Requirement

The leak rate is computed by deterministic code using exact decimal arithmetic (no binary floating point). A model never computes, checks, rounds or explains a rate. Each result stores: its inputs (transactions, full charge in force, dates), method, rule-set content version, algorithm version, result at full precision, and the display value. Display precision is an admin setting; comparison with the threshold uses the unrounded value.

Priority (F5 file): Must (Pack-1)

Source (F5 file): AIF-05; DI4; PR03 7.9; S84 84.102 "Leak rate"; SME:CL, AR

Open question (F5 file): Rounding is not stated in the source (Q11)

## Grounding

Tag: PARTIAL: REUSE for storage, versioning, replay and exemptions; PARTIAL for exactness and the comparison. CG5 (a registered calculation extension point) is stale: it is built (Run 9 PEN-06 to 09, M084).

- Registry, runs, replay, hashes: `ICalculation` (`CalculationContracts.cs:162`), registry (`Calculations.cs:116-136`), `calc_run` append-only with inputs, results, `prior_run_ids`, `parameter_set_id`, `input_hash`, `result_hash` (M084:108-136, `CalculationServices.cs:639-644`), replay `POST /calculations/runs/{id}/replay` (`CalculationEndpoints.cs:52`), audit `calculations.run.completed` with results and hashes (:656-663). A released version is never changed; a new algorithm is a new `Version` beside the old (golden vectors per version, `CalculationGoldenVectorTests.cs:9-18`).
- Exempt from rules and AI: only a person runs a calculation (K507, `CalculationServices.cs:747-752`, 403 `calculation_actor_not_allowed` plus `calculations.run.refused`); no reference path from Rules, Automation or AI to the Calculations projects (`Run9RoundR1CalcTests.cs:101-113, 198-220`).
- F5-REF-18-1 (the comparison): the engine event compares the STORED RESULT (`Crossed`, `CalculationServices.cs:690-700`), and the existing `ratio_annualized` stores only the rounded rate (`Calculations.cs:52`): 20.004 stores as 20.00 and does not exceed 20. Fix inside the new classes, no engine change.
- F5-REF-18-2: `decimal` division enters rounding at 28 digits; the decision must be made by cross-multiplication on exact products (`S x 365 x 100 > limit x C x days`), the quotient is for display.
- F5-REF-18-3: the float scan covers only `Wrenchwell.Modules.Calculations*`, `Inventory*`, `Purchasing*` (`Run9RoundR1CalcTests.cs:372-385`, :378) with a planted-file control (:387-396); new refrigerant files outside those directories are not scanned until the list is extended.
- F5-REF-18-4, F5-REF-18-5: subject kind `asset` with the appliance as subject and `series_key` `appliance:<asset id>`, site mandatory (`CalculationServices.cs:318, 429-440, 708-715`); the full charge in force arrives as an attribute input source (`:352-376`, PEN-17) so a charge correction recomputes (`AttributeRecomputeJob.cs:15-23`).
- F5-REF-23-3 (the parameter-set shipment gap, belongs here because the arithmetic needs the thresholds): no manifest key delivers calculation parameter sets; they are tenant rows created by `POST /calculations/parameter-sets` and approved by a different person.

## Design

- Three registered classes in `Wrenchwell.Modules.Calculations` (spec 2.6), `decimal` only, every missing input a RESULT state (`Required: false` or a sentinel), results as strings: `state`, `state_reason`, `rate_percent` (display), `rate_percent_exact` (scale 12), `exceeds_flag` (exact decision by cross-multiplication), the steps, `limit_used`, `full_charge_used`. Event `limit_exceeded` on `exceeds_flag` Gt `exceeds_floor` (`0`): the unchanged engine therefore compares the exact decision; the stored 12-digit quotient is never compared.
- Stored per result (all by the engine): inputs (the transaction id, pounds, the date, the full charge text used, rule set, category, effective reason), `input_sources` (the attribute, the as-of date), the method (the calculation name), the parameter set id, code and version (which names the rule set and category), algorithm version, the prior run ids, result hash, the display value and the exact value. A result opened a year later shows these through `GET /refrigerant/transactions/{id}/calculation` and the replay.
- Display precision is the parameter-set values `rounding_mode` and `rounding_scale` (a person-approved set, so the display is an approved setting); the stored exact value never changes with it.
- Parameter sets: manifest key `calculation_parameter_sets` (materialized as DRAFT rows at switch-on, spec 2.7); a missing approved set is surfaced as "unknown, parameters not approved" (no run stored, audited `refrigerant.rate.not_run`); approval is a person's act through the existing route.
- The calculation runs for the posting person; rules, AI, imports, sync and API keys cannot run or alter it (K507). No endpoint or job in this round accepts an AI actor for a rate, a rounding or an explanation (structural test).
- Float scan: extend the directory list at `Run9RoundR1CalcTests.cs:378` to the refrigerant module and Contracts projects and to the `Wrenchwell.Data/HandWritten` files named `*Refrigerant*`, with a planted-file control per location; entity decimals are `decimal` and columns `numeric` (disclosed amendment of a Run 9 test, register entry per the O9 rule).
- Golden vector files per class (`Tests.Unit/Run14/Data/calc_<name>_v1.json`, `"status": "draft"`); the Run 9 `Shipped[]` array gains the classes; R3 embeds them for the customer self-test (REF-26).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette Landry [SME]: show me the full charge and the arithmetic; four steps on the screen with the numbers in them, and the unknown state instead of a zero [INF].
- Priya Nair [SME]: the calculation module version is stored on every result and an algorithm change never silently restates old results; a new algorithm is an explicit, approved re-run (a new `Version` beside the old) [INF].
- Walter Fontaine [SME]: an inspector asks for the November rate for one unit; the rate as calculated that day and the restated one must both be readable with their dates [INF].
- Anil Raman [SME]: what time are you using; the calculation uses the stored site-local date of the event, not the date the job ran [INF].

## Acceptance

### REF-18-AC1: the same inputs give the same result on every run and after a restore (source acceptance)
- **Given** Alpha, appliance RTU-12 circuit A (full charge 100.000 lb from 2027-01-01), a stored run for an addition of 15.0000 lb
- **When** `POST /calculations/runs/{id}/replay` is called, the database is restored from backup into a clean environment and the replay is called again
- **Then** both replays return `match` true with the stored `result_hash` equal to the replayed one, and the stored inputs, prior ids, parameter set code and version and algorithm version are identical

### REF-18-AC2: a result opened a year later shows its exact inputs
- **Given** the run of AC1 stored on 2027-03-01, a later correction of the full charge from 100.000 lb to 90.000 lb effective 2027-01-01 (correction kind), and a reader on 2028-03-01
- **When** the reader opens the transaction calculation read
- **Then** the first run shows full charge 100.000, the arithmetic of its four steps, the parameter set and version it used and the transaction date; the superseding run shows full charge 90.000 and the old run stays visible with the run that restated it; neither value is shown as zero or rounded in the stored text

### REF-18-AC3: the comparison uses the unrounded value
- **Given** a rolling method set with limit 20 and rounding scale 2, charge 100.000 lb
- **When** additions of 20.0000 lb, 20.0040 lb and 20.0001 lb are posted on three separate appliances with the same charge
- **Then** the first is `does_not_exceed` (`rate_percent` 20.00, `exceeds_flag` 0, no event); the second is `exceeds` although `rate_percent` shows 20.00 (`rate_percent_exact` 20.004000000000, `exceeds_flag` 1, `calc.limit_exceeded` emitted once); the third is `exceeds` (`rate_percent_exact` 20.000100000000)

### REF-18-AC4: the decision survives a non-terminating quotient
- **Given** an annualizing set with limit 1738.095238095238, charge 3.000 lb, a prior addition 7 days earlier
- **When** an addition of 1.0000 lb is posted (the exact rate is 36500 / 21 = 1738.095238095238095...)
- **Then** `rate_percent_exact` is stored as 1738.095238095238, `exceeds_flag` is 1 (36500 > 1738.095238095238 x 21 = 36499.999999999998) and the event is emitted; a reader comparing the stored strings would get "equal", and a structural test proves no code compares `rate_percent_exact`

### REF-18-AC5: floats are refused by the build
- **Given** the structural float scan over the Calculations, refrigerant and refrigerant data files
- **When** a planted file in each scanned location declares a `double`, a `float`, a `Double` or a `Single`
- **Then** the scan fails naming the file for every location, and passes on the real files; the calculation and entity types use `decimal` and the columns `numeric`

### REF-18-AC6: a model never computes, a person runs it (negative)
- **Given** an AI actor, a rule action, an import-source actor, an API key and a sync replay actor
- **When** each attempts to post an addition that would run the calculation and to call `POST /calculations/runs`
- **Then** each calculation is refused 403 `calculation_actor_not_allowed` with one `calculations.run.refused` row, no `calc_run` row exists for the attempt, no endpoint of this round accepts an AI actor for a rate, and the Rules, Automation and AI projects still have no reference to the Calculations or refrigerant projects (structural)

### REF-18-AC7: parameters come from approved data, never from code
- **Given** a fresh organization, administrators Leo Marchetti and Imani Brooks (Imani switches the pack on), Dana Okafor
- **When** the switch-on is repeated, Leo approves one materialized set, Imani drafts a set by hand through the existing route and tries to approve it herself, and Dana posts an addition before any approval
- **Then** 23 DRAFT sets exist once (the second switch-on adds none), Leo's approval succeeds with `calculations.parameterset.approved`, Imani's approval of her own hand-drafted set is 403, Dana's row is saved with no run and an audited `refrigerant.rate.not_run` (`parameters_not_approved`) and the screen shows "unknown"; after approval a refresh stores the run; a structural test finds no regulatory figure (10, 20, 365, 2026-01-01) as a literal in the calculation classes outside the formula constants

### REF-18-AC8: an algorithm change never silently restates
- **Given** stored runs of `leak_rate_rolling` v1 and a test registration of `leak_rate_rolling` v2 beside it
- **When** a new addition posts and a person asks for a re-run under v2
- **Then** the v1 runs are unchanged (v1 results and hashes identical), the new addition uses the version the service resolves from the content (v1 until a content change selects v2), and a v2 re-run is an explicit, audited supersession by a person

### REF-18-AC9: isolation, replay and concurrency
- **Given** the stored runs of AC1, Tess Whitfield (Bravo) and one post request with `Idempotency-Key` K7
- **When** Tess calls the calculation read and the replay for Alpha's run and transaction ids, K7 is sent five times, and two additions on one appliance are posted at the same moment
- **Then** Tess gets 404 (same body as unknown) for both; the five sends give one row and one run; the concurrent additions are serialized by the appliance lock and both runs store their priors (`prior_run_ids`); negative controls NC1 (Dana reads, 200) and NC2 (Dana replays, 200)

## Deferred

The result states shown to the user, the exceedance consumer and clocks (REF-23), restatement notification (REF-24), shadow classes (REF-25) and the customer-run self-test (REF-26) are R3. A new algorithm version re-run action is not built (REF-18-AC8 proves only that registering a second version restates nothing).
