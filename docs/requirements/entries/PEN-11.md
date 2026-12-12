---
id: PEN-11
title: "Event-triggered regulated PM"
module: "Pack enablement (PEN, Module K)"
priority: Should
phase: run9
slice: "K"
round: "R1"
status: Resolved
source: "Grounding K1 PEN-11; Module K PEN-11; CG-07; F1 G6; SAF-26"
tag: PARTIAL
decisions: ["D28", "D29", "D31", "PK10"]
owner-overlap: "PMS-03 hard maximum interval (built), PMS-05 event trigger (built; allow-list), PMS-14, custody check-out (assets.custody.checked_out), pre-use inspection (scheduling.inspection.*), AM-03"
screens: []
components: []
---

# PEN-11 - Event-triggered regulated PM

## Requirement

Full source text: "**Event-triggered regulated PM.** A PM can be due \"on next use\" (event trigger, PMS-05) and also carry a hard maximum interval (PMS-03); whichever comes first applies"

## Grounding

- Tag: PARTIAL. REUSE (built): "whichever comes first" with a hard maximum for event-only PMs: `PmShared.Dates` (`PmShared.cs:124-140`: a PM with meter or event triggers only has no calendar due and its latest allowed date is its effective due), `PmGenerator.cs:250` effective due is the hard maximum when earlier, hard-max breach record `RecordHardMaxBreachesAsync` (:284); schema `pm_schedule.hard_max_value, hard_max_unit, hard_max_action`, `ck_pm_schedule_regulated` (M047:75-134), `pm_trigger.kind IN ('calendar','meter','event')` (M047:326-333); entry `PMS-03.md` AC2. NET-NEW: a "next use" event on the allow-list.
- `PmEventCodes` has five codes (asset_status_changed, work_order_completed, checklist_step_failed, request_converted, inspection_failed; `PmR4Contracts.cs:93-111`); audit events for use exist: `assets.custody.checked_out` (event-catalog.md:625; `Assets/Custody.cs`) and `scheduling.inspection.*` (kind `inspection_preuse`, M047).
- SAF-K1-29: "on next use" assumes a selectable use event; none is on the allow-list and PMS-05 AC4 is allow-list only. Resolution: add `asset_checked_out` (mapped to `assets.custody.checked_out`) to `PmEventCodes.AuditEventOf`, one dictionary line, no schema change.
- SAF-K1-30: an event trigger makes a cycle AT the event time, that is "due when use starts", not "due before next use". Resolution: this entry delivers "due on the check-out event"; a pre-use gate that blocks the check-out until the PM is done is a different rule and is not built in this run (stated in Out of scope).

## Design

- `PmEventCodes.AuditEventOf` gains `asset_checked_out` mapped to `assets.custody.checked_out`; `ClockEventCodes` (PEN-07) lists the same code (one owner per fact, structural test). `AutomationTriggerEvents` is not changed (automation does not get a use event in this run).
- No migration. The hard maximum already works with an event-only trigger. The PM trigger form already lists the allow-list; no new field.
- Loop guard unchanged (the sweep skips rows written by the PM worker); idempotency by `uq_pm_cycle_instance_key` with cycle key `e:<audit id>`.
- Audit: existing `scheduling.pmcycle.generated` for the cycle, `scheduling.pmcycle.missed` or the hard-max breach record as built; no new event, table or record type. RS: audit (unchanged).

Protected attributes: for a regulated PM the hard maximum and trigger changes need an approved proposal (`scheduling.pmschedule.version_proposed` and `.version_approved`, as built); AI never edits them (D30).

## SME lens notes

AI lenses, not experts; no legal or compliance sign-off.

- Terrence Boudreaux [SME]: a pre-use inspection due "next time the unit goes out" is how a fleet shop thinks about it; the hard maximum catches the unit that sits for months.
- Walter Fontaine [SME]: do not claim "inspection before use" when the product only creates the task at check-out; the screen text says "due when checked out".

## Acceptance

### PEN-11-AC1: Event first (source acceptance, event wins)

- **Given** regulated PM "Forklift 7 pre-use check" on asset FL-7 with an event trigger `asset_checked_out` and a hard maximum of 90 days, last completed 2027-01-10 (site America/Chicago)
- **When** FL-7 is checked out on 2027-02-15
- **Then** the sweep creates one cycle with cycle key `e:<audit id>` due 2027-02-15 (the day of use), and once that cycle is completed the 90-day hard maximum counts again from its completion date

### PEN-11-AC2: Hard maximum first (hard maximum wins)

- **Given** the same PM, no check-out of FL-7 after 2027-01-10
- **When** the daily PM job runs on 2027-04-10 and again on 2027-04-11
- **Then** the effective due date is 2027-04-10 (90 days after 2027-01-10), the instance is overdue on 2027-04-11 and the hard-max breach is recorded once with its configured action

### PEN-11-AC3: Event not on the allow-list is refused (negative)

- **Given** the PM trigger form
- **When** an administrator saves an event trigger with code `asset_borrowed`
- **Then** it is refused 422 "Choose a registered event" and nothing is stored (PMS-05-AC4 control still passes)

### PEN-11-AC4: Same check-out twice gives one cycle (idempotent)

- **Given** the audit row of the 2027-02-15 check-out
- **When** the sweep processes it twice (cursor reset)
- **Then** exactly one instance exists for the cycle key (`uq_pm_cycle_instance_key`)

### PEN-11-AC5: Tenant and site isolation with a negative control

- **Given** a check-out of asset FL-7 in organization A at site "South" and an unrelated asset check-out in organization B
- **When** the sweep runs for each organization, and an out-of-site user of A and a user of B open the generated instance
- **Then** B's check-out creates nothing for A and A's nothing for B (negative control: each creates its own), and both strangers get 404 `not_found`

### PEN-11-AC6: Audit written with the cycle

- **Given** a cycle generated from a check-out
- **When** the sweep transaction commits
- **Then** `scheduling.pmcycle.generated` exists in the same transaction with the source event row id; with a forced audit failure no instance is stored

## Out of scope here

A pre-use gate that blocks a check-out while the PM is overdue (SAF-K1-30) is not built; it would be a separate blocking rule on custody.

## Resolution (Run 9 R1)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 001e535 (R1a) and bb5d058 (R1b) by the QA Engineer subagent before the code; code 03f7f06 (calculation registry), bfe6c56 and c726925 (clock engine, review tasks, calculated step, PM hooks, M084-M087), 8eceb1d (screens and E2E).
- Suites: backend unit 2209/2209; structural Run 9 R1 green (AM01_AC3 included once these entries are Resolved); integration Run9 214/214, Clock|Deadline|Pm|Reminder|SiteSchedule 557/557, Checklist|Step|Grants|Provisioning|Isolation 1372/1374 then 46/46 after K569 (the remaining red is the pre-existing order-dependent R9-F1); frontend unit 1799/1799; E2E run9-r1 3/3 three times; route sweep green; clock and PM chains 22/22.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack (not live-auth-owed: no security finding resolved by static proof here). The orchestrator closes after merge.
