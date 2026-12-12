---
id: PEN-12
title: "Keep-running option for a non-regulated PM"
module: "Pack enablement (PEN, Module K)"
priority: Could
phase: run9
slice: "K"
round: "R1"
status: Resolved
source: "Grounding K1 PEN-12; Module K PEN-12; CG-08; F2 CG10; FDA-16"
tag: NET-NEW
decisions: ["D28", "D29", "D31", "PK10"]
owner-overlap: "PMS-14 auto-suspend (built), PM schedule versions and change proposals, AM-02, WOM-47 out-of-service"
screens: ["PM schedule form (existing, one new checkbox)"]
components: []
---

# PEN-12 - Keep-running option for a non-regulated PM

## Requirement

Full source text: "**Keep-running option for a non-regulated PM.** A PM can be marked \"keep running while the asset is out of service\", overriding the automatic suspend in PMS-14 for that PM only. Default is off"

## Grounding

- Tag: NET-NEW (small and additive; the logic to override exists). Not found by: `keep_running`, `keep running` in `pm_schedule` columns (M047:75-125) or `PmGenerator.cs`.
- Auto-suspend rule: `PmGenerator.cs:184-189` `if (outOfService && !p.Regulated && i.State != PmInstanceStates.Suspended)` sets Suspended with cause `asset_out_of_service`; resume when the asset returns (:190-195); audited `SchedulingEvents.InstanceRebased` (:206-207, event `scheduling.pminstance.rebased`); causes in `PmSuspendCauses` (`pm_schedule.suspend_cause`, M047:78).
- Versioned attributes: `pm_schedule_version.snapshot jsonb` and `pm_change_proposal.changed_attributes` (M047:209,256); regulated PMs need an approved proposal (`PmScheduleService.cs:145,445`).
- SAF-K1-31: the auto-suspend acts on PM instances, not on the schedule; "that PM only" is a schedule flag evaluated per instance. The cause `asset_out_of_service` is also used by manual flows, so the check goes in `MembershipAsync` (:150-199) only.
- SAF-K1-32: the AM-02 exemption keys on the PM's `Regulated`, not on a clock (see PEN-04 SAF-K1-09). Resolution: this entry changes the PM condition only; clocks are untouched.

## Design

Data (additive; small migration for PM, number assigned at build): `app.pm_schedule.keep_running_when_out_of_service boolean NOT NULL DEFAULT false`; CHECK `ck_pm_schedule_keep_running` `(NOT keep_running_when_out_of_service OR NOT regulated)` (a regulated PM already keeps running; the flag is refused there, so a later change to regulated needs the flag cleared first). The field is added to the version snapshot and `PmScheduleView`.

Service: the single condition at `PmGenerator.cs:184` becomes `outOfService && !p.Regulated && !p.KeepRunning && state != Suspended`. If the flag is turned on while an instance is suspended with cause `asset_out_of_service`, the next membership sweep resumes it by the same re-base rule as return to service (no pile of overdue orders, PMS-14 AC3). A manual suspend (cause `manual`) is never overridden.

API (permission area.verb reused): the field is part of the existing PM schedule create and edit bodies (`scheduling.edit`); no new route.

Audit and retention: the toggle is written by the existing PM schedule edit event `scheduling.pmschedule.edited` with the field and old and new value; no new event, table or record type. RS: audit (unchanged mechanism).

Protected attributes: not a regulated-PM attribute (refused there); AI never sets it (D30).

Thin screen: one checkbox on the existing PM schedule form, off by default, help text "The PM keeps generating work while the asset is out of service."

## SME lens notes

AI lenses, not experts; no legal or compliance sign-off.

- Marcus Delacroix [SME]: a dock-door inspection should keep coming due even while the unit is out of service for another reason; the default stays "suspend" so a planner does not drown in work for a dead asset.
- Rosalie Thibodeaux [SME]: when an asset is out of service the crew can usually do the lubrication that was missed; opt-in per PM is the right size.

## Acceptance

### PEN-12-AC1: Default is off and the PM suspends as today (regression)

- **Given** a non-regulated PM "Lubricate conveyor C-3" created without touching the new field
- **When** asset C-3 is set out of service on 2027-05-03
- **Then** the field is false, the instance is Suspended with cause `asset_out_of_service` and `scheduling.pminstance.rebased` is audited, as before

### PEN-12-AC2: Keep running overrides the suspend for that PM only (source acceptance)

- **Given** two non-regulated PMs on asset C-3: "Lubricate" with `keep_running_when_out_of_service` true and "Inspect belts" with it false
- **When** C-3 is set out of service on 2027-05-03 and the sweep runs
- **Then** "Lubricate" stays Active and keeps generating work orders, "Inspect belts" is Suspended

### PEN-12-AC3: Not allowed on a regulated PM (negative)

- **Given** a regulated PM
- **When** a planner sets keep running on it
- **Then** the call is refused 422 "Regulated PMs already keep running; this option is for non-regulated PMs" and the database CHECK refuses a direct update

### PEN-12-AC4: Turning it on resumes a suspended instance without a pile of overdue orders

- **Given** "Inspect belts" Suspended since 2027-05-03 (cause `asset_out_of_service`) and "Inspect belts" edited on 2027-05-10 to keep running, and a manually suspended PM (cause `manual`) edited the same way
- **When** the next membership sweep runs
- **Then** the out-of-service instance resumes re-based (one due instance, not one per missed interval) and the manual suspend stays

### PEN-12-AC5: Edit permission, tenant and site isolation with a negative control

- **Given** a user with `scheduling.view` only, a user of organization B, an out-of-site user of A, and a planner of A at the PM's site (negative control)
- **When** each tries to set the flag on the PM
- **Then** the first gets 403, the second and third get 404 `not_found`, and the planner succeeds

### PEN-12-AC6: Audit event with old and new value

- **Given** the planner sets the flag
- **When** the transaction commits
- **Then** `scheduling.pmschedule.edited` is written in the same transaction with the field `keep_running_when_out_of_service` false to true; with a forced audit failure the field is unchanged

## Resolution (Run 9 R1)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 001e535 (R1a) and bb5d058 (R1b) by the QA Engineer subagent before the code; code 03f7f06 (calculation registry), bfe6c56 and c726925 (clock engine, review tasks, calculated step, PM hooks, M084-M087), 8eceb1d (screens and E2E).
- Suites: backend unit 2209/2209; structural Run 9 R1 green (AM01_AC3 included once these entries are Resolved); integration Run9 214/214, Clock|Deadline|Pm|Reminder|SiteSchedule 557/557, Checklist|Step|Grants|Provisioning|Isolation 1372/1374 then 46/46 after K569 (the remaining red is the pre-existing order-dependent R9-F1); frontend unit 1799/1799; E2E run9-r1 3/3 three times; route sweep green; clock and PM chains 22/22.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack (not live-auth-owed: no security finding resolved by static proof here). The orchestrator closes after merge.
