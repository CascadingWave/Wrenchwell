---
id: REF-25
title: "Both methods in parallel: a labeled shadow result that is never the record"
module: "Pack C Refrigerant (REF)"
priority: Should
phase: run14
slice: "F5"
round: "R3"
status: Resolved
source: "F5 file row REF-25 (S84 84.106(l)(3)(iii)); grounding G2 (REF-25); Addendum RR9"
tag: NET-NEW
decisions: ["RR9", "RR7", "RR8"]
owner-overlap: "REF-19 and REF-20 (R2: the official classes and the shared helper), REF-21 (R2: one method per site, lock counts official names only), REF-22 (deferred Could: method change workflow uses the two-method listing), REF-27 (deferred)"
screens: ["Transaction result panel (gray shadow section)", "Appliance results history"]
components: ["LeakRateAnnualizedShadowV1", "LeakRateRollingShadowV1", "shadow parameter sets", "GET /refrigerant/transactions/{id}/result"]
---

# REF-25 - Both methods in parallel

## Requirement

The pack also computes the method that is not in use, as a labeled **shadow result** that is never the record. It supplies the two-method listing for REF-22. Each calculation screen shows the official result and, in a separate gray section, the shadow result with "not the record".

Priority (F5 file): Should (Pack-2)

Source (F5 file): S84 84.106(l)(3)(iii)

Open question (F5 file): none

## Grounding

Tag: NET-NEW (small). The registry can host two calculations on one series key without interference (priors are filtered by `calculation_name`, `CurrentSeriesAsync` `CalculationServices.cs:710`). `calc_run` is append-only and has no flag column, so "shadow" is a separate registered name.

- F5-REF-25-1: every run emits its declared events (`Crossed` runs for every run, `:630`). A shadow must declare **no** events; it is two additional classes with `Events = []` (RR9), so a shadow can never start a clock. A descriptor test asserts the empty list.
- F5-REF-25-2: the lock rule of REF-21 counts only the official names (not shadows).
- Shadow runs need approved parameter sets of their own names (`calc_parameter_set` is per calculation name and version); the pack ships draft items for them (one owner per number, same values as the official sets); shadow unavailable until approved.
- Shared arithmetic through the R2 internal static helper; exact decimal only; the float scan covers the directory.

## Design

- `LeakRateAnnualizedShadowV1` and `LeakRateRollingShadowV1`, names `leak_rate_annualized_shadow`, `leak_rate_rolling_shadow`, same inputs as the official classes, results `state`, `rate_percent`, `rate_percent_exact` plus label key `not_the_record = "true"`. No `CalcEventSpec`. `SeriesScope = Series`; no `window_days` (as the rolling class).
- The posting service (R2) runs the shadow after the official run, same occurred-at, same series key; a shadow failure or missing parameter set never fails the post.
- Display: gray section "Shadow result (the method this site does not use), not the record". The shadow never appears in reports as a result, never in packets as the record, and never creates a candidate or a clock.
- Recompute: shadow series recompute through PEN-09 like any series; no restatement notice for shadows.
- Permissions: shown with `refrigerant.view`; no write route of its own. Same actor rules (person and recompute job only).
- Audit: `calculations.run.completed` as built (calculation name carries `_shadow`); nothing new.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Refrigerant coordinator [SME]: I want to see what the other method would say before I ask to switch, but it must not look like a result [INF].
- Colette (counsel lens) [SME]: a shadow rate that exceeds must never start anything; if it can emit an event someone will eventually wire it to a clock [INF].

## Acceptance

### REF-25-AC1: the screen shows the official result and a gray shadow section (source acceptance)
- **Given** site Depot North on the annualizing method and appliance RTU-4 with a posted addition
- **When** Luis Ortega opens the result panel
- **Then** the official result is shown as the record; a separate gray section shows the rolling-average shadow result labeled "not the record"

### REF-25-AC2: a shadow that exceeds starts nothing
- **Given** an addition for which the shadow method is "exceeds" and the official method is "does not exceed"
- **When** the posting completes and the clock starter job runs
- **Then** no `calculations.event.emitted` row exists for the shadow, no clock, review task, candidate or notification is created, and the official result is unchanged

### REF-25-AC3: descriptors declare no events and the registry accepts them
- **Given** the registered calculations
- **When** the structural test reads the descriptors of the two shadow classes
- **Then** `Events` is empty, names are unique with the official names, and a planted shadow with an event declaration fails the test (control)

### REF-25-AC4: shadow unavailable without content, and the lock ignores shadows
- **Given** an organization whose official parameter sets are approved but whose shadow sets are still draft, and a site with only shadow runs
- **When** an addition posts and an admin tries to change the site method
- **Then** the post succeeds and the shadow section says "not available, content not approved"; the method lock (REF-21) treats the site as having no official calculation

### REF-25-AC5: permission and cross-organization (negative)
- **Given** Alpha appliance RTU-4 with a shadow run, a Bravo administrator and an Alpha user without `refrigerant.view`
- **When** each requests the result
- **Then** Bravo gets 404, the user without the permission gets 403, an Alpha user with `refrigerant.view` gets 200 including the shadow section (NC1, NC2); a rule cannot run the shadow (403 `calculation_actor_not_allowed`)

### REF-25-AC6: replay and concurrency
- **Given** an addition posted five times with the same operation id and a concurrent late entry for the same appliance
- **When** the requests complete
- **Then** one official run and one shadow run exist for the replayed post; the late entry recomputes both series in occurred-at order without a duplicate shadow run

## Deferred

The method-change workflow (REF-22) and the informational "as of" and "what if" rates (REF-27) are deferred (Could).
