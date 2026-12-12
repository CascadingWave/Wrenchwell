---
id: WOM-17
title: "Time recorded per user per work order by timer or manual entry"
module: "Work orders (WOM)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R5 (R5a code 0d5f323; R5b tests fadf3ad; R5b code and R5 close commit); full suite 3465/3465 (unit 1289, structural 161, integration 2015 incl. Run3 1097), frontend 710/710, E2E 144 on a fresh database (run3-r5a and run3-r5b green), 0 failed requests on 27 Run 3 pages, on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3 s2_rows.md WOM-17; cmms-business-requirements.md line 74; Architecture Addendum v1 D15; round R5"
parent: "Row: 'Time is recorded per user per work order by timer or manual entry, with estimate versus actual. Entry effort (taps and fields) for timer and manual entry: target to be set with a practitioner.'"
decisions: ["D15", "Q7", "PR03 8.6"]
owner-overlap: "WOM-17 owns time_entry; WOM-18 prices it; WOM-42 supplies occurred-at and recorded-at; WOM-30 governs correction after close"
screens: ["scr-wom-execute", "scr-wom-time-add", "scr-wom-detail"]
components: []
---

# WOM-17 - Time per user per work order

## Requirement

Source row text (grounding_B1.md, WOM-17): "Time is recorded per user per work order by timer or manual entry, with estimate versus actual. Entry effort (taps and fields) for timer and manual entry: target to be set with a practitioner." Priority Must, phase 1a, evidence CMP 4/4; SME:RT; PR03 8.6; decision Q7 (a timer I can start and forget, edit after). The effort target is not set; build with the working default of the 3-tap routine path (PD16) and measure.

Screens: the timer and the 'Log time' action sit on scr-wom-execute; manual entry is scr-wom-time-add (page or dialog); scr-wom-detail shows entries, estimate and actual. Permission area: work_orders (execute for own time, edit for another person's time, correct for corrections, administer for rates elsewhere).

Reuse status: NET-NEW aggregate `time_entry` (user, work order, optional asset line, started_at, duration, occurred_at, recorded_at server-set and never editable, late-entry flag and reason, rate snapshot). Grounding_A section 1: found by time.?entry, labor: no code exists. REUSE: `IClock` for server time (SharedKernel), audit through `IAuditWriter` (`Modules.Audit/AuditWriter.cs`), `X-Client-Operation-Id` idempotent create (`Api/Infrastructure/ClientOperations.cs`), the late-entry rule of WOM-42, and the site time zone (`app.site.time_zone`).

Decision: a timer is stored server side as an open entry (started_at, no end) so it survives leaving the app; a running timer past an admin limit prompts the user and offers 'ask for a fix' (a correction request, see WOM-30). Decision: two technicians on one job are two entries. Decision: a time entry can be added to a Closed order only as an addendum (WOM-30).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: she forgets to stop the timer overnight; a timer past the admin limit needs a prompt and an easy 'ask for a fix' path (Q11 RT) [V grounding_B1 WOM-17].
- Marcus Delacroix [SME]: two technicians on one job are two entries, not one doubled [V grounding_B1].
- Raymond Guidry [INF]: the rate is snapshotted on the entry so that a later rate change does not rewrite history (see WOM-18).
- Walter Fontaine [SME]: a backdated start is where audits look first; occurred-at and recorded-at both stored, flagged late beyond the margin (WOM-42) [V grounding_B1 WOM-42].
- Whether the estimate is hours per order or per asset line is [U]; lean: per order.

## Acceptance

### WOM-17-AC1: Timer survives leaving the screen

- **Given** a technician with work_orders.execute on an In progress order
- **When** they start the timer on scr-wom-execute, close the browser and return an hour later
- **Then** the timer is still running, shows elapsed time computed from the server start, and stopping it creates one time entry with user, order, duration and occurred-at

### WOM-17-AC2: Manual entry with estimate versus actual

- **Given** an order with an estimate of 4 hours
- **When** a technician adds a manual entry of 6 hours on scr-wom-time-add with occurred-at two days earlier and a late-entry reason
- **Then** the entry saves with recorded-at set by the server, scr-wom-detail shows estimate 4, actual 6 and variance +2, and one audit event workorders.timeentry.logged is written

### WOM-17-AC3: Own entries and permission (negative)

- **Given** technician A, technician B, a Read-only/Auditor and a user of organization B
- **When** A tries to edit B's entry, the auditor tries to add one, and organization B requests the entry by id
- **Then** A is refused (403), the auditor sees no add action, organization B gets 404, and no entry changes

### WOM-17-AC4: Forgotten timer (SME edge)

- **Given** a timer running past the admin-set limit
- **When** the technician next opens the order
- **Then** a prompt offers 'Stop at a time I choose' or 'Ask for a fix', the chosen stop time is stored as occurred-at with a late-entry flag when it exceeds the margin, and the original start is kept

### WOM-17-AC5: Phone on a slow link

- **Given** a technician on a 320 px screen with the connection dropping
- **When** they tap Stop and the save fails
- **Then** the screen says 'Not saved, no connection' with a Retry button, no success message appears, the retry carries the same client operation id, and exactly one entry exists afterwards

## Out of scope here

Labor cost and rates (WOM-18), downtime (WOM-19), approval of timesheets, overtime rules, payroll export.

## Open questions

- Effort target for timer and manual entry (taps and fields): to be set with a practitioner.

## Test notes

backend: open timer lifecycle, late-entry rule, idempotent create. api: 403 and 404. isolation: `time_entry` isolation class with negative control. e2e (@phone): timer start, leave, return; retry after failure.
