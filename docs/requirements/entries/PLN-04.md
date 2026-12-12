---
id: PLN-04
title: "Frozen week and break-ins"
module: "Planning (PLN)"
priority: Should
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/s3_rows.md row PLN-04; W/grounding_B2.md section 1 PLN-04; Module B PLN-04 (PR03 4.9)"
parent: "PLN-04 (Module B). Round R6."
decisions: ["Addendum D15", "Addendum D24", "Addendum D4"]
owner-overlap: "PLN-01 (lock marker on board), PLN-02 (moves into a frozen week), PLN-14 (frozen-schedule and break-in fields), PLN-10 (break-in notice), WOM-07 (broke_into_schedule)"
screens: ["scr-pln-freeze", "scr-pln-board"]
components: []
---

# PLN-04 - Frozen week and break-ins

## Requirement

Full source text: "Frozen week: the schedule locks at an admin-set time; work added afterwards is flagged as a break-in. A break-in is defined separately from reactive work: a break-in is any work order added to the frozen week after the freeze (planned or not), a reactive work order is unplanned work by work order type. PMs generated automatically after the freeze are excluded from break-ins (PR03 4.9)". The freeze is also the source for the break-in fields on WOM-06 and WOM-07.

Screens: scr-pln-freeze (freeze setting per site: weekday, local time, week start; frozen weeks list and break-ins), scr-pln-board (lock icon with the word "Frozen", break-in badge, confirm dialog). Permission area: scheduling (scheduling.freeze to set the freeze, thaw it or override a break-in with a reason; scheduling.move to schedule, which hits the confirm).

REUSE: `IScheduleFreezePoint.FreezePointAsync(siteId, DateOnly week)` (Work.Contracts ListContracts.cs:167, currently `NoScheduleFreezePoint` returning null in Hosting WorkRegistration.cs:22, no production consumer), `broke_into_schedule` set today only by manual `POST /work-orders/{id}/broke-in` (Api WorkOrderEndpoints.cs:118) [V grounding_A section 2]. NET-NEW: `schedule_freeze` (per site, with a snapshot of the order ids in the week at freeze time so "added after" is provable), the freeze job in the Worker per-org loop (idempotent by data), the first real consumer of the freeze point, break-in evaluation.

Decision: a break-in is a non-auto-generated order scheduled into a frozen week that was not in the freeze snapshot. PMs generated automatically after the freeze are never break-ins and send no break-in notice (system actor path). An order in the snapshot moved to another day of the same week is not a break-in; moved out and back stays in the snapshot. Created before the freeze but scheduled in afterwards is a break-in. A person's generate-now into a frozen week is a break-in. No freeze configured means no flags, stated on the screen. A changed setting applies to future freezes only. The freeze time is evaluated in the site zone including DST.

State table, schedule freeze (Open > Frozen > Elapsed):

| From | To | Event | Roles | Guard | Timer |
|---|---|---|---|---|---|
| Open | Frozen | freeze job at the set local time | system; scheduling.freeze may freeze early | site has a freeze setting | freeze time in site zone |
| Frozen | Open | thaw | scheduling.freeze (Supervisor) | reason required | none |
| Frozen | Elapsed | week end passes | system | none | week end in site zone |

Audit: `scheduling.schedulefreeze.frozen`, `scheduling.schedulefreeze.thawed`, `scheduling.schedulefreeze.breakin` (carries order id, reason, planned/reactive classification). One supervisor notice per break-in event (PLN-10 service), never for a post-freeze PM.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: break-in and reactive must stay two flags or schedule compliance is meaningless [V grounding_B2].
- Planner confirmation of the break-in definition and whether a reason is required when adding to a frozen week are [U] (the source says "Planner to confirm"); lean: reason required, entered in the confirm dialog.
- Edge cases [INF]: multi-site organizations freeze per site; cancelled orders stay in the snapshot; DST week; thaw then refreeze keeps the first snapshot ids and adds none silently.

## Acceptance

### PLN-04-AC1: Emergency into the frozen week is a break-in and reactive

- **Given** a site frozen Thursday 15:00 (site zone)
- **When** a Planner schedules an emergency order into next week at 16:00 Thursday
- **Then** the order is flagged break-in and is also reactive by type, a confirm with reason was required, and `scheduling.schedulefreeze.breakin` is audited

### PLN-04-AC2: Post-freeze PM is not a break-in

- **Given** a PM order generated automatically on Friday after the freeze into the frozen week
- **When** generation completes
- **Then** no break-in flag, no notice and no `breakin` audit row exist for it

### PLN-04-AC3: Planned work added is a break-in, not reactive

- **Given** a planned order created before the freeze but not in the snapshot
- **When** a Planner schedules it into the frozen week
- **Then** it is a break-in and not reactive

### PLN-04-AC4: Snapshot orders move freely

- **Given** an order in the freeze snapshot scheduled Tuesday
- **When** it is moved to Wednesday of the same week
- **Then** no break-in is flagged

### PLN-04-AC5: Permission and no setting (negative)

- **Given** a Planner without scheduling.freeze, and a site with no freeze setting
- **When** the Planner tries to thaw, and another order is scheduled at the unset site
- **Then** the thaw is refused (403) and the unset site shows "no freeze configured" and sets no flags

### PLN-04-AC6: Tenant isolation and site scope

- **Given** freezes at Sites A and B in organization A, and organization B
- **When** an A user limited to Site A reads freezes, or a B user requests an A freeze id
- **Then** only Site A's freeze appears, and the B user gets 404

## Out of scope here

KPI computation (Run 6; PLN-14 captures the fields); the response-clock fields on WOM-06.

## Open questions

- Reason when adding to a frozen week: lean required.

## Test notes

backend: snapshot at freeze, break-in matrix, DST freeze time, job idempotent. api: 403/404. e2e: confirm dialog.

## Resolution (Run 4)

- Evidence: Run 4 round R6a (backend, frontend; the R6a commit) on branch feature/20261104-wrenchwell-run4. Frozen week and break-ins (scr-pln-freeze): per-site rule (app.site_freeze_rule; no rule = no flags and the screen says so), job creates and freezes weeks at the site-local freeze moment (DST-correct) with the snapshot, Freeze now and Thaw (reason, before the week starts), break-in = an order not in the snapshot scheduled into a frozen week (reason, broke_into_schedule, once per order per week, supervisors notified), reactive kept separate, snapshot orders move freely, PMs generated by the sweep are not break-ins while a person's Generate now is; IScheduleFreezePoint first consumer; break-ins CSV audited. Tests: FreezeTests, R6aIsolationTests; vitest pln-r6a; E2E run4-r6a.
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).

## Review fix round 2 (Run 4)

- Evidence: Review fix round 2 commit (see the round 2 STOP IDLE) on branch feature/20261104-wrenchwell-run4. G7 (K178): the break-ins CSV needs scheduling.export at the site. Tests: ReviewFix2SitesTests G7_*.
- Disposition: resolved, verified by automated tests (red-first plus sibling, full regression at the round head); not yet live-verified in an orchestrator walk (Gate 5).
