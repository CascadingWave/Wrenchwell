---
id: REF-45
title: "Repair outcome state derived by code; a failed outcome starts the plan clock"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R4"
status: Resolved
source: "F5 file row REF-45 (F5-REF-45-1..3); grounding G3 (REF-45)"
tag: NET-NEW
decisions: ["RR17", "RR11", "RR12", "RR29"]
owner-overlap: "REF-44 (anchor), REF-53 (R5: plan record and plan completion), REF-20 and REF-18 (R2: the next calculation), REF-48 (R5), PLN-09 (calendar months), PEN-42 derived validity pattern"
screens: ["refrigerant/exceedances/:id (outcome)", "refrigerant/exceedances (outcome column)"]
components: ["ExceedanceOutcome.Compute (read model)", "ruleSets refrigerant.rule.<set>.outcome (content)", "config list refrigerant_outcome_states", "plan_trigger entry hand-off in ExceedanceService (R5 starts ref84.plan from the entry)", "entry kind outcome"]
---

# REF-45 - Repair outcome state

## Requirement

**Repair outcome state.** Code derives one state per exceedance: **verified** (successful follow-up test); **presumed repaired** (12 months after the follow-up test with no further addition, or inspections or ALD find no leaks) [V S84 84.106(d)(2)]; **confirmed** (the next leak-rate calculation does not exceed); **failed** (the next calculation exceeds, or the appliance keeps leaking after required repairs and tests). A failed outcome starts a plan clock (REF-53) [V S84 84.106(h)(1)(iii)]. R4 wording: the clock starts from a `plan_trigger` entry the service writes in the posting person's request (entries are human actor; R5 starts `ref84.plan` from that entry); deviation from a direct clock insert, see Design. The "12 months" is 12 calendar months (PLN-09). The 82.157 set counts the 12 months from the repair [V S82 82.157(d)(2)]; the start is content. Acceptance (F5): follow-up passed 10 Jan; no addition by 10 Jan next year: presumed repaired; an addition on 20 Feb exceeding the threshold: failed, plan clock starts.

Priority: Must (Pack-1). Source (F5): S84 84.106(d)(2), (h)(1)(iii); S82 82.157(d)(2). Open question: when exactly "continues to leak above" is true (Q2); the product does not answer it, a person's `outcome` entry can state it.

## Grounding

Tag: NET-NEW (derivation) on REUSE parts. Source: G3 REF-45.

- Nothing derives a state per exceedance. A derived-validity pattern exists for another purpose (`app.derived_validity`, `ValidityDeriver`, PEN-42; FL16 over entries). 12 calendar months = `SiteDateMath.AddMonths(date, 12)` (month-end clamp).
- F5-REF-45-1: "failed" (the next calculation exceeds) makes the posting person's request create a NEW chain for the later exceedance; the old chain is marked failed by correlation (same appliance, later than the follow-up pass). Entries are human actor only (`M113:79`), so a system job cannot write an `outcome` entry: compute the state at read time and let a person confirm where a record is needed (RR17: derived by code).
- F5-REF-45-2: presumed repaired = anchor date + 12 months with no addition; the anchor is the follow-up pass entry for the 84 set, the repair date for the 82 set (content). F5-REF-45-3: the failed outcome starts the plan clock by the posting service or a person's confirm; nothing closes automatically.
- The plan template (`ref84.plan`, 30 days) and its record are R5; R3 ships the template code (R3 table 2.2 lists `ref84.plan` as started by R5 from a hook).

## Design

- `ExceedanceOutcome.Compute(record, entries, calcRuns, additions, asOf)`: states `open`, `verified`, `confirmed`, `presumed_repaired`, `failed` (list `refrigerant_outcome_states`); precedence `failed` > `confirmed` > `presumed_repaired` > `verified` > `open`.
  - anchor: ruleSets `...outcome.anchor` = `followup_pass` (earliest `followup_test` `held` date) or `repair_date` (latest leak `repaired_on`); none yet = `open`.
  - `failed`: the first calculation run after the anchor (series of the appliance, occurred-at order) has state `exceeds`, or a person's `outcome` entry `failed` exists.
  - `confirmed`: the first calculation run after the anchor has state `does_not_exceed`.
  - `presumed_repaired`: `asOf >= AddMonths(anchor, presumed_months)` with no non-voided addition after the anchor outside the content list `ignore_reason_codes`, or a person's `outcome` entry `presumed_by_inspection`.
  - `verified`: anchor exists, none of the above.
- `presumed_months` (12), anchors and reason lists are content with citation, unverified; no number in code.
- `GET /refrigerant/exceedances/{id}` returns the state, the dates that decided it and `asOf`; the list has an outcome filter.
- Failed hand-off (spec 4.6): when E2 is created, `ExceedanceService` adds to the EARLIER exceedance E1 an entry `plan_trigger` (kind `continues_to_leak`, trigger date = E2's exceedance date, cause E2) attributed to the posting person; R5's clock template `ref84.plan` (`first_only`) starts from that entry through the engine, so a replay cannot start it twice; audit `refrigerant.exceedance.outcome_failed` and `refrigerant.exceedance.plan_trigger_recorded`, notice `ref_outcome_failed`. A person's `outcome` entry `failed` (permission `refrigerant.create`, reason) does the same. If R5's layout version with `plan_trigger` is not active, the event and notice are written and the screen offers one tap "record plan trigger". R4 creates no plan record and no direct clock row.
- Retrofit or retirement: a new rule-set chain (R5) is not an outcome here.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Compliance lead lens: "presumed" is a state with a date she can read, not a quiet closure; she still closes the record herself [INF].
- Counsel lens: what counts as continuing to leak is open (Q2); the app derives only from calculations and entries it can show [U].
- Reliability lens: outcome and component data together show which repairs hold [INF].

## Acceptance

### REF-45-AC1: presumed repaired after 12 calendar months (source acceptance)
- **Given** an exceedance at RK-1A created 2026-12-20 (repair clock due 2027-01-19), a `held` follow-up test on 2027-01-10 (state `verified`), and no addition afterwards
- **When** the read model runs for asOf 2028-01-09 and 2028-01-10
- **Then** the state is `verified` on 2028-01-09 and `presumed_repaired` on 2028-01-10 (AddMonths 12), and the detail lists the deciding dates

### REF-45-AC2: a later exceeding addition makes it failed and starts the plan clock
- **Given** the state `presumed_repaired` on 2028-01-10
- **When** Marcus Reyes posts an addition on 2028-02-20 whose result exceeds
- **Then** the first exceedance shows `failed`, a `plan_trigger` entry dated 2028-02-20 exists on it, written under Marcus's request, and the plan clock (R5 template `ref84.plan`, due from content) starts from that entry, a second exceedance E2 exists with its own chain, one `refrigerant.exceedance.outcome_failed` row is written, and the roles of `ref_outcome_failed` are notified

### REF-45-AC3: confirmed by the next non-exceeding calculation
- **Given** a `held` follow-up on 2027-01-10 and an addition on 2027-02-15 whose result does not exceed
- **When** the read model runs
- **Then** the state is `confirmed`, and a later exceeding addition changes it to `failed` only if that addition is the first calculation after the anchor (not the case here), so the state stays `confirmed`

### REF-45-AC4: the 82.157 set counts from the repair date
- **Given** an appliance on the 82 set whose content anchor is `repair_date`, latest leak repaired 2027-01-05, follow-up passed 2027-01-10
- **When** the read model runs for asOf 2028-01-05 and 2028-01-10
- **Then** the state is `presumed_repaired` from 2028-01-05, and a content version that sets the anchor to `followup_pass` changes the date only for chains started under it

### REF-45-AC5: a person records a failed outcome; nobody else can
- **Given** a verified exceedance, Marcus, an API key and an automation rule
- **When** Marcus adds an `outcome` entry `failed` with reason "Leak at the same coil continued after repair; seen on the 2027-04-02 walk", and the key and rule try the same
- **Then** Marcus's entry is saved, the state is `failed`, the `plan_trigger` entry and the plan clock exist once; the key and rule are refused with `regulated_action_person_only`, no entry or clock changes

### REF-45-AC6: replay and calendar edge
- **Given** the posting of AC2 sent five times, and a second appliance whose follow-up passed on 2028-02-29 (a leap day)
- **When** the service and the read model run
- **Then** one `plan_trigger` entry and one plan clock exist (`first_only`), E2 exists once, and for the leap-day anchor the presumed date is 2029-02-28 (month-end clamp of 12 calendar months), shown by a unit test

### REF-45-AC7: isolation with negative control
- **Given** Alpha's two exceedances, Ravi Shah (Depot South only) and Nadia Cole (Bravo)
- **When** each reads the outcome or posts an `outcome` entry on Alpha's Harbor record
- **Then** both get 404 with the same body; negative control NC1: Elena Marsh at Harbor reads, 200; NC2: Marcus posts an outcome entry, 200

## Deferred

The plan record, signature and completion clock are R5 (REF-53). The definition of "keeps leaking" (Q2) and the 82.157 start date confirmation stay with counsel. A job that notifies when a state changes to `presumed_repaired` is not built (the tile shows it).
