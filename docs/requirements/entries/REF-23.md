---
id: REF-23
title: "When the calculation runs and what it says: five result states, strictly greater on the exact value"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R3"
status: Resolved
source: "F5 file row REF-23 (S84 84.106(b), (c); S82 82.157(b), (c)); grounding G2 (REF-23); Addendum RR7"
tag: PARTIAL
decisions: ["RR7", "RR11", "RR27", "RR4"]
owner-overlap: "REF-18 to REF-21 (R2: arithmetic classes, parameter sets, method choice), REF-12 (R2: not required reasons), REF-19 (needs review), REF-09 and REF-14 (R1/R2: posting and reversal), REF-41 (R4: exceedance record), REF-68 (R7: data-quality items)"
screens: ["Transaction result panel (refrigerant/transactions/:id)", "Quick add result (REF-71)", "Appliance results history"]
components: ["LeakRateResultService", "LeakRateCatchUpService", "GET /refrigerant/transactions/{id}/result", "GET /refrigerant/appliances/{id}/results", "POST /refrigerant/appliances/{id}/calculations/catch-up", "calc event payload parameter_set_code and rule_set"]
---

# REF-23 - When the calculation runs and what it says

## Requirement

The calculation runs when a leak-service addition posts, in the order of the occurred-at dates. Possible results: **exceeds**, **does not exceed**, **unknown** (full charge, category or rule set missing), **needs review** (REF-19) and **not required** (REF-12). "Exceeds" means **strictly greater than** the threshold for the category; a result equal to the threshold does not exceed. Thresholds come from content. No zero is ever shown for missing data.

Priority (F5 file): Must (Pack-1)

Source (F5 file): S84 84.106(b), (c); S82 82.157(b), (c); SME:CL

Open question (F5 file): none

## Grounding

Tag: PARTIAL. The run, the stored result, the strict comparison and the occurred-at order are built (Run 9); the result interpretation, the "no approved content yet" path and the catch-up are new.

- Run on post: `ICalculationRunner.RunAsync` stores the run in the caller's request (`CalculationServices.cs:312-340`); a run earlier than the latest current run of the series queues recompute (`:337-338`).
- Strict compare: `CalcComparisons.Gt` (`CalculationContracts.cs:24`), `CalcMath.Compare` `value > limit` (`:150`). The event compares the STORED result (`Crossed`, `CalculationServices.cs:690-700`), so the event must point at `rate_percent_exact` (RR7, F5-REF-18-1); R2 builds that, R3 tests it end to end.
- A missing approved parameter set refuses 422 `calc_no_parameter_set` (`:332-333`); the posting must never be blocked (REF-10 principle).
- States are result strings (`state`), vocabulary `exceeds | does_not_exceed | unknown | needs_review | not_required` (G2 reconciliation).

F5- findings:
- F5-REF-23-1: category or rule set missing cannot select a parameter set, so no run exists; the state is derived and shown, never stored as a zero.
- F5-REF-23-2: a fresh tenant has no approved parameter sets (second-person approval, RR7); the addition saves, shows "unknown, pending content approval", and a person's catch-up runs it later.
- F5-REF-23-3: restated later runs are redone by the recompute job within one worker cycle, not at once (acceptable).

## Design

- `LeakRateResultService.Interpret` maps a `CalcRunView` to `LeakRateResult`; `DeriveWithoutRun` handles: rule set `undetermined` -> unknown (reason `rule_set_undetermined`), `none` -> not required (`not_covered`), category missing -> unknown (`category_missing`), no approved parameter set -> unknown (`pending_content_approval`, audit `refrigerant.calculation.deferred`). Full charge missing is returned by the calculation itself as `unknown` (inputs `Required:false`).
- The decision is always the stored `state` and the event compare on `rate_percent_exact`; the display value (scale 2) never decides. Screen shows both when they differ ("10.00, exact 10.004, exceeds").
- Event payload gains `parameter_set_code` and `rule_set` (REF-30). Shadow runs never emit (REF-25).
- Catch-up: `POST /refrigerant/appliances/{id}/calculations/catch-up` (person, `refrigerant.edit`, operation id) runs run-less transactions in occurred-at order; found exceedances are candidates, not records (RR11).
- Permissions: read `refrigerant.view`; post by the technician baseline (`refrigerant.create`) per RR27; rules, AI, imports, sync, API keys get 403 `calculation_actor_not_allowed` with audit `calculations.run.refused`.
- Audit: `calculations.run.completed`, `calculations.event.emitted` (as built), new `refrigerant.calculation.deferred`, `refrigerant.calculation.caught_up`.
- Data-quality: the unknown reasons feed the REF-68 source (R7); until then the result panel shows the reason.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Refrigerant coordinator [SME]: "exceeds" on 10.004 when the screen says 10.00 will start an argument; show the exact value next to the display value [INF].
- Colette (counsel lens) [SME]: never say violation or compliant; "exceeds" is the neutral word the rule uses [INF, U].
- Walter (inspector lens) [SME]: an unknown must say why, and must never be a zero in a table [INF].

## Acceptance

### REF-23-AC1: strict comparison at the threshold (source acceptance)
- **Given** organization Alpha, appliance CH-2 (comfort cooling, full charge 1000 lb, rule set 84.106 set) and an approved parameter set with limit 10 and 365 days since the last addition
- **When** Luis Ortega (technician, `refrigerant.create`) posts additions that compute 10.00 percent (100 lb), 10.01 percent (100.1 lb) and, on another appliance with the same data, 10.004 percent (100.04 lb)
- **Then** the first result is "does not exceed" and emits no event; the second is "exceeds" and emits `limit_exceeded`; the third shows display "10.00" and exact "10.004" and is "exceeds"

### REF-23-AC2: blank full charge is unknown, never zero (source acceptance)
- **Given** appliance RTU-9 with no full charge value and an approved parameter set
- **When** Luis posts an addition of 12 lb
- **Then** the transaction saves, the result is "unknown" with reason "full charge missing", no rate and no zero is shown, a data-quality item names the appliance, and no event is emitted

### REF-23-AC3: no approved content yet does not block the posting
- **Given** a new organization whose draft parameter sets are not yet approved
- **When** Luis posts an addition and, later, Dana Whitfield (admin) approves the sets and an administrator with `refrigerant.edit` calls catch-up twice with the same operation id
- **Then** the first post returns 201 with state "unknown, pending content approval" and audit `refrigerant.calculation.deferred`; catch-up runs the pending transactions in occurred-at order once; the second call returns the first response and creates no second run

### REF-23-AC4: needs review and not required are result states, not errors
- **Given** two additions on one appliance on the same day, and an addition coded as new installation (exempt)
- **When** each posts
- **Then** the same-day second addition is "needs review" with no number (201, stored run); the exempt addition is "not required" with the reason code; neither is a 422

### REF-23-AC5: actor and permission (negative)
- **Given** a rule `r1`, an AI assistant session, an import job and an API key, and a user with `refrigerant.view` only
- **When** each tries to run or post a leak-rate calculation, and the view-only user posts
- **Then** the first four get 403 `calculation_actor_not_allowed` with `calculations.run.refused` audit and no run; the view-only user gets 403; Luis (`refrigerant.create`) gets 201 (negative controls NC1, NC2)

### REF-23-AC6: cross-organization isolation
- **Given** transaction T1 in Alpha at Depot North, an administrator of Bravo, and an Alpha user with scope only at Depot South
- **When** each calls `GET /refrigerant/transactions/{T1}/result`
- **Then** both get 404 with the same body and no state, rate or tag leaks; an Alpha user at Depot North gets 200

### REF-23-AC7: replay and concurrency
- **Given** a technician's addition submitted five times with the same `X-Client-Operation-Id`, and two additions for one appliance with the same occurred-at posted concurrently
- **When** the requests are processed
- **Then** one transaction and one run exist for the replayed post; the concurrent pair store two runs ordered by (occurred-at, root run id, id), the second queues no duplicate recompute, and both results are readable in that order

## Deferred

Per-category threshold content and the arithmetic classes are R2 (REF-18 to REF-21). Exceedance record and work orders from an "exceeds" result are R4 (REF-41). The data-quality report source is R7 (REF-68).
