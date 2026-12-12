---
id: REF-55
title: "Chronically leaking appliances: calendar-year totals at 125 percent of full charge and the 1 March report clock"
module: "Pack C Refrigerant (REF)"
priority: Should
phase: run14
slice: "F5"
round: "R5"
status: Resolved
source: "F5 file row REF-55 (S84 84.106(j), (m)(4); S82 82.157(j), (m)(4)); grounding G4 (REF-55)"
tag: PARTIAL
decisions: ["RR7", "RR9", "RR12", "RR13", "RR20", "RR4"]
owner-overlap: "REF-18 to 26 calculations (R2, R3), REF-12 reason codes (R2), REF-24 restatement (R3), REF-29 clock templates (R3), REF-56 data package, REF-57 official, REF-67 reports (R7)"
screens: ["Chronic leakers (refrigerant/chronic-leakers)", "Chronic leaker statement (refrigerant/plans/:id style form)"]
components: ["calculation chronic_leaker_annual (+ shadow)", "ChronicLeakerBatchService", "GET /refrigerant/chronic-leakers", "POST /refrigerant/chronic-leakers/runs", "clock templates ref84.chronic_report (R3) and ref82.chronic_report (R5), fixed_date, started through IReviewClockStarter", "chronic_leaker_report_statement record type", "calculation_parameter_sets"]
---

# REF-55 - Chronically leaking appliances: calendar-year totals at 125 percent of full charge and the 1 March report clock

## Requirement

**Chronically leaking appliances.** For covered appliances of 15 lb or more (50 lb under the 82.157 set), the pack totals refrigerant added in each calendar year and flags an appliance at 125 percent or more of full charge. A report-due clock runs to March 1 of the next year. The pack builds the data package of the source's report items (REF-56). The working definition of the annual loss is the year's added pounds divided by full charge times 100 [U].

Priority (F5 file): Should (Pack-1)

Source (F5 file): S84 84.106(j), (m)(4); S82 82.157(j), (m)(4) [V]

Open question (F5 file): the annual figure and the purge exclusion are not defined in the sections read (Q10)

## Grounding

Tag: PARTIAL (the one allowed code addition family is a registered calculation; the clock kind and the batch route are glue).

- Calculation registry and events: `ICalculation` (versioned, pure, stored inputs and hashes), `ICalculationRunner`, event specs on `CalcDescriptor`, series and supersede (`CalculationContracts.cs:162-251`); a pack may add only arithmetic in `Wrenchwell.Modules.Calculations` (`:158-160`). Only `ActorKind.User` runs a calculation (K507, `CalculationServices.cs:747-752`); rules and AI have no reference (`Run9RoundR1CalcTests.cs:101-113,198-220`).
- Clock `fixed_date` with `fixed_month`, `fixed_day`, `fixed_year_offset` exists in the engine (`ClockContracts.cs:11,97,223`, `NextFixed` `:190-199`: the next 1 March strictly after the start) but is unreachable from pack data (RR12 adds the keys; R3 owns the change).
- Parameter sets are versioned and approved by another person (`calculation_parameter_set`); RR7: a missing approved set is "unknown", the manifest key `calculation_parameter_sets` provisions DRAFT sets.

F5- findings (G4):
- F5-REF-55-1: the annual added percent is arithmetic and belongs in a registered calculation (tamper evidence and replay), not in a report query; name `chronic_leaker_annual` v1 (G4 proposed `ref_annual_added_percent`; reconciled here with G2's naming style).
- F5-REF-55-2: the clock starts on a calculation event `chronic_leaker_flagged` (clock code `calc.chronic_leaker_flagged`, `ClockEventStarter.cs:227-243`), idempotent by series key; a restatement supersedes and does NOT restart the clock.
- F5-REF-55-3: threshold 15 or 50 lb and 125 percent are parameter sets, not code.
- Deviation from G4: G4 suggested an annual job running the calculation. Only a person may run it (RR7, K507), so the job creates a reminder and the person runs a batch route.

## Design

- Calculation `chronic_leaker_annual` v1 (exact decimal, stored inputs and hashes; no float or double, the structural scan is extended to the new files): inputs per appliance (series key = appliance id, R2): the calendar year (site-local), the additions of that year from `refrigerant_transaction` (occurred-at dates in the site zone, reasons per R2), the effective-dated full charge, the rule set and the approved parameter set. Parameters (`refrigerant.<rule_set>.chronic_leaker`): `min_full_charge_lb` (15 or 50), `threshold_percent` 125, `comparison gte`, `charge_basis year_end`, `exempt_in_sum` (empty by default: all additions count, conservative), `rounding_scale`. States: `not_required` (full charge below the minimum), `unknown` (full charge unknown or parameter set not approved, never a zero), `not_flagged`, `flagged`. The decision compares `added_lb * 100 >= threshold_percent * full_charge_lb` exactly (no division before the decision); `percent_exact` and `percent_display` are both stored. Event `chronic_leaker_flagged` is declared only by this class (payload `parameter_set_code`, `rule_set`, `period_end` = 31 Dec of the year).
- Shadow: `chronic_leaker_annual_shadow` declares NO events and can never start a clock (RR9 pattern); used for the year-to-date preview, shown labelled "not the record".
- Batch: `POST /refrigerant/chronic-leakers/runs` (person with `refrigerant.create` and `calculations.create`) runs the calculation for every appliance of a site for a CLOSED calendar year (site-local date after 31 December of the year, else 422 `year_not_closed`; preview mode allowed for the current year through the shadow); idempotent by input hash; audit `calculations.chronicleaker.batch_run`. A worker job `ChronicRunDueJob` after 1 January only creates the notification and task for the coordinator; it never runs a calculation.
- Clock: `ref84.chronic_report` is shipped by R3 (kind `fixed_date`, 1 March, year offset 0, regulated, marked hook R5), `ref82.chronic_report` by R5 (same shape, citation 82.157(j)). The record-mode batch, in the same person request (RR11 pattern), get-or-creates a `chronic_leaker_report_statement` DRAFT for each flagged appliance and year (`source_ref chronic:<appliance id>:<year>`) and starts the clock on it through R3's `IReviewClockStarter` with start date 31 December of the year (the next 1 March strictly after it is 1 March of the next year) and start key `chronic:<root run id>`; one clock per appliance and year, replay returns the same. The event `chronic_leaker_flagged` is kept for audit and notification only; no clock template listens to it. Late runs still show 1 March of the next year and overdue honestly.
- Restatement: a late addition or a correction supersedes the result (R3); the clock is not restarted; if the restated result is no longer flagged the person sees a task and may mark the clock not applicable with a reason (R3 action), never automatically.
- Statement: record type `chronic_leaker_report_statement` (regulated, official slot, REF-57) linked to the stored run id; REF-56 builds the package from content fields.
- Screens: list by year with percent, state, clock due, statement link, "run for year" and "preview" buttons, "full charge unknown" group; report definition `ref_chronic_leakers` and tile `refrigerant.chronic_due`.
- Audit: new `calculations.chronicleaker.batch_run`; existing `calculations.run.*`, `calculations.event.emitted`, `calculations.run.superseded`, `calculations.run.refused`, clock events. Permissions: view `refrigerant.view`; run: preview `refrigerant.create` plus `calculations.create`, record mode `refrigerant.approve` plus `calculations.create` (it creates statement drafts and starts regulated clocks).
- Retention: runs follow calculation retention; the statement R6 defaults. Migrations: none.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette Landry [SME]: the year's added pounds over full charge is what everyone computes by hand in January; 125 percent exactly must flag, 124.99 must not, and a leak repaired in March still counts [INF, U].
- Anil Raman [SME]: the denominator is the full charge in force, not "the latest"; a corrected full charge restates last year and the screen must show both [INF].
- Walter Fontaine [SME]: the statement is the official's; the product lists the facts and the date it is due [INF].

## Acceptance

### REF-55-AC1: 130 lb on a 100 lb charge flags and starts the 1 March clock (source acceptance)
- **Given** Alpha, appliance RC-301 (full charge 100 lb effective 2026-01-01, 84.106 set, parameter set approved), additions in 2027 of 70 lb on 2027-02-10 and 60 lb on 2027-09-14, and Marcus Bell (`refrigerant.approve`, `calculations.create`)
- **When** Marcus runs the batch for 2027 on 2028-01-03
- **Then** the result is `flagged` (130 percent), event `chronic_leaker_flagged` is emitted, a statement draft exists and one review task and the clock `ref84.chronic_report` exist on it, start date 2027-12-31, due 2028-03-01, and `calculations.chronicleaker.batch_run` is written

### REF-55-AC2: exact boundaries
- **Given** RC-302 (full charge 80 lb, additions exactly 100 lb), RC-303 (full charge 80 lb, additions 99.999 lb), RC-304 (full charge 14.999 lb), RC-305 (full charge 15.000 lb, additions 20 lb), and an 82.157-set appliance with full charge 49.9 lb
- **When** the 2027 batch runs
- **Then** RC-302 is `flagged` (exactly 125 percent, `gte`), RC-303 is `not_flagged` (stored `percent_exact` 124.99875), RC-304 is `not_required`, RC-305 is `flagged` (133.33 percent) , the 49.9 lb appliance on the 82 set is `not_required` (minimum 50 lb), and the 84-set 15 lb boundary uses the parameter set not code

### REF-55-AC3: unknown full charge is unknown, never zero
- **Given** RC-306 with additions in 2027 and a blank full charge, and an organization whose chronic parameter set is still DRAFT
- **When** the batch runs
- **Then** RC-306 is `unknown` with the reason "full charge unknown", no flag, no clock, listed in the "full charge unknown" group; with the draft parameter set every result is `unknown` with "parameter set not approved" and no exception reaches the user

### REF-55-AC4: restatement does not restart the clock
- **Given** the flagged RC-301 with its clock due 2028-03-01 and a late addition of 30 lb dated 2027-12-20 posted on 2028-02-10 for RC-307 (previously 120 lb on 100 lb, not flagged)
- **When** the recompute restates RC-307 and, separately, RC-301's full charge is corrected so its percent falls to 110
- **Then** RC-307's result is superseded by a flagged one and its clock starts once (start date 2027-12-31, due 2028-03-01, shown overdue if run after that date); RC-301's old result stays visible, the new result is `not_flagged`, its clock is NOT restarted or closed, and a task offers "mark not applicable" for a person to decide with a reason

### REF-55-AC5: only a person runs it, and the preview is not the record
- **Given** a rule action, an AI session, an API key and an import batch, and a preview for the current year
- **When** each calls the batch route or the calculation runner for 2027, and Marcus requests a preview for 2028-06-01
- **Then** the four are refused 403 `calculation_actor_not_allowed` with `calculations.run.refused`; the preview runs the shadow, is labelled "not the record", emits no event and starts no clock; a record-mode run for 2028 is 422 `year_not_closed`

### REF-55-AC6: replay and concurrency
- **Given** the batch of AC1
- **When** Marcus runs it twice and two coordinators run it at the same moment
- **Then** no duplicate result, task or clock exists (idempotent by input hash and series key), the second call returns the existing run ids, and a failing audit writer rolls back the batch for that appliance

### REF-55-AC7: isolation (negative)
- **Given** Alpha's results, Bravo's administrator and an Alpha user whose site scope excludes Cold Store 2
- **When** each calls `GET /refrigerant/chronic-leakers?siteId=...&year=2027` and the batch route for Alpha's site
- **Then** both get 404 with the same body as a missing site, no appliance tag or percent appears; NC1 (Marcus reads, 200), NC2 (Marcus runs the batch, 200)

## Deferred

The purge-exclusion handling and the first-use package (REF-28, deferred); a different denominator or exempt reasons (content parameters change by a new approved parameter set, Q-R5-5); the "what if" view (REF-27).
