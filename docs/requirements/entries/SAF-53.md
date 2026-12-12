---
id: SAF-53
title: "Permit board"
module: "Pack A Safety (SAF, Module F1)"
priority: Should
phase: run12
slice: "F1"
round: "R2"
status: Resolved
source: "F1 file row SAF-53 (Should, Pack-1); CG G1; G3 grounding SAF-53"
tag: PARTIAL
decisions: ["Addendum S17 (k), (l)", "Addendum S25", "Addendum S26", "Addendum S3", "SFD7", "PMS-22", "RPT-19", "PLT-12"]
owner-overlap: "SAF-48 (past end, cancel), SAF-51 (children), SAF-52 (supervisor alert), SAF-54 (entrants, deferred), PMS-22 (reminders), RPT-19 (dashboard tiles), PEN-52 (pack-off blockers)"
screens: ["Permit board (new, scr-prm-board)"]
components: []
---

# SAF-53 - Permit board

## Requirement

Full source text: "**Permit board.** A live list per site of open permits (template, space or object, supervisor, authorized end time, time left, entrants count), expiry reminders, and an alert to the supervisor when a permit passes its end without cancellation. Extension point: PMS-22, RPT-19."

## Grounding

Tag: PARTIAL. REUSE: expiry reminders and claim table, pack-off blocker for open permits, dashboard list tile kind, `cmp_permits` report as a base. NET-NEW: a site list endpoint and screen, reminders and past-end alerts to the site supervisor, alerts for permits on assets or locations, "past end, not cancelled" state.

- No site list: `GET /permits/status` needs `workOrderId` or subject (`PermitService.cs:102-120`; `PermitsDocumentsHoldsR5Endpoints.cs:47-48`).
- `cmp_permits` omits pending permits, supervisor, subject, entrants, time left (`ComplianceReports.cs:70-73,164-177`); stubs `cmp_permit_register` and RW-CM-06.
- `PermitReminders` notify only the person who entered the permit (`PermitService.cs:496,513-515`); template `work_order_permit_expiring` (`system-seed.json:134,803`); audit `workorders.permit.reminder_sent`.
- `PermitExpiry` alerts site supervisors only when the work order is In progress (`WorkOrderPermits.cs:~236-237`), so an asset or location permit gets no notice; expiry flips the status.
- `PermitPackBlocker` blocks pack-off on `current` and `pending` (`PackSwitchBlockers.cs`; `Hosting/R7Registration.cs:49`).
- Dashboard tiles `kpi|report|list` (RPT-19): a permit board is a list tile source plus a screen; none registered.

SAF findings: (i) F1 says alert when a permit passes its end uncancelled; the engine's expiry alerts only for in-progress work orders. (ii) F1 cites reminders to the supervisor; built reminders go to the enterer. (iii) `cmp_permits` is not a board. Entrants count has no data until SAF-54 (deferred), so the count comes from the template field flagged `counts_entrants`.

## Design

Rulings: S17 (k) permit board per site with expiry alerts to the site supervisor role; (l) permit instance screens; S25 (list tile through the tile registry); S26 (notification types from the manifest); S3 (open permits block pack-off, surfaced). RS: permits are regulated records.

- Endpoint: `GET /permits` (`.Requires(Areas.WorkOrders, Actions.View)`, site scoped: the user's sites only) with filters `siteId`, `status`, `templateId`, `subjectKind`, `cursor`. Row: id, number, template name and version, subject (kind, id, display name), supervisor (the signer of slot 1, or the named `entry_supervisor` while pending), status, board state (`pending`, `current`, `expiring` when within the version's lead time, `past_end_not_cancelled`, `parent_cancelled_child_open`), issued, expires (UTC and site-local text), minutes left, entrants count (entries of fields with `counts_entrants`, blank when the template has none), open children count. Default sort: past end first, then least time left.
- Alerts (replace the enterer-only and in-progress-only behaviour): `PermitReminders` notify the enterer, the slot 1 signer and the holders of the Supervisor role at the permit's site, at each `reminder_lead_minutes` before expiry; `PermitExpiry` on flipping to `expired` notifies the same set for permits on a work order, an asset or a location, and repeats once per site-local day until cancelled (claim row per permit per day in `app.reminder_log`). Manifest notification type `permit_expiry` (variants `lead` and `past_end`), in-app and queued email as built, no egress. Audit `workorders.permit.reminder_sent` (existing) and `workorders.permit.past_end_alert_sent`.
- State: an `expired` permit with no `cancelled_at` is "past end, not cancelled" until cancelled (SAF-48); `PermitPackBlocker` counts it as open.
- Screens (R9-F19 closed): lazy route `permits` with `scr-prm-board` (list and filters), `scr-prm-detail`, `scr-prm-new`, `scr-prm-print`; menu item "Permits" guarded `needs('work_orders.view')`; strings in `core/strings/prm.ts`; route file `permits.routes.ts`. Existing list pattern: filter bar, table, row click to detail; no novel design.
- Dashboard: list tile source `permit_board` registered in the tile registry (S25); "not set up" when the pack is off.
- Audit: no table; events above.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.

- Walter Fontaine [SME]: the board answers "what is open in my plant right now and who owns it"; a permit past its end is the one he wants at the top, in red words, not hidden.
- Rosalie Thibodeaux [SME]: the alert goes to the person who can walk to the space, not only to whoever typed the permit in.

## Acceptance

### SAF-53-AC1: board rows and time left

- **Given** at Plant 1 (America/Chicago) on 2027-07-13 at 10:00: current permit "P-0060" (cse_entry, space "Tank T-4", supervisor Dana Reyes, ends 12:00, two `entrants_added` entries) and pending "P-0061"
- **When** a Plant 1 user opens the board
- **Then** P-0060 shows Tank T-4, Dana Reyes, ends "12:00 PM CDT", 120 minutes left, entrants 2; P-0061 shows `pending`; a user whose sites exclude Plant 1 sees neither

### SAF-53-AC2: alert on pass without cancellation, to the supervisor

- **Given** P-0062 on an asset (no work order) ending 2027-07-13 12:00, enterer Luis Ortiz, site supervisor Mei Okafor
- **When** the expiry job runs at 12:01 and again at 12:20, and the next day 07:00
- **Then** Luis, Dana and Mei each get one `past_end` notice at 12:01, none at 12:20, one on 2027-07-14; the board shows `past_end_not_cancelled`; after cancel no further notice

### SAF-53-AC3: lead reminders reach the supervisor, not only the enterer (negative of the old behaviour)

- **Given** version lead 30 minutes and P-0060 ending 12:00
- **When** the reminder sweep runs at 11:31
- **Then** Dana and Mei receive the reminder in addition to Luis; the earlier enterer-only list is not used

### SAF-53-AC4: tenant and site isolation with negative control

- **Given** the permits of Alpha, a Bravo administrator and an Alpha user outside Plant 1
- **When** each calls `GET /permits?siteId=<Plant 1>` and `GET /permits/{id}`
- **Then** both get an empty list for the site filter and 404 for the id, same body as unknown; NC1 a Plant 1 user sees the rows (200), NC2 creates a permit (201)

### SAF-53-AC5: pack-off blocked by a permit past its end

- **Given** P-0062 expired and not cancelled
- **When** an administrator switches the confined-space family off for Plant 1
- **Then** the switch is refused with the open permit listed (existing PEN-52 message), and after cancel it succeeds

### SAF-53-AC6: audit same transaction, idempotent alert

- **Given** the alert claim row and audit write fail together once, then the job reruns
- **When** the sweep runs twice
- **Then** exactly one `workorders.permit.past_end_alert_sent` per recipient set per day exists and no notice was sent without its audit row

## Deferred

Entrants count from a real entry log waits for SAF-54 (S29); until then the count is the post-sign entries of the flagged field.

## Resolution (Run 12 R2)

- Evidence (commits on feature/20261116-wrenchwell-run12): R1 review fixes 2a616a3c; schema 2b640d84 (M119, M120; F668) and M121 in da1e494d; red tests by the QA Engineer subagent before the code 4adb440b (R2b), ea814c5b (R2c), 9fae3bb2 (R2e); code da1e494d (permit engine), 4357adae (board, offline, review, F683 retention), 24d5f24f (permit screens), ba219ab1 (R2e fixes and restored structural rules); E2E fb88706b and its UI-only signing amendment.
- Suites: integration INT/Run12 337/337 at R2c plus R2e 6/6 and Run12.R2*+R1Guard 118/118; permit/hold 365-419, seal/closeout 178, clock 249, retention 115, feed 176, signing 60; structural sweep of every class scanning Permit/Work files green after the fixes; unit 2435; frontend 2159/2159; mobile 920 passed; E2E run12-r2 chain and desktop/phone green with UI signing, run12-r1, run3-r4b, route-sweep-r6 green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. AC4 annotated: a site outside the user's sites (or another organization's) answers 404 with the unknown-permit body, not an empty list (kickoff rule: a record outside the viewer's sites answers the same 404 as an unknown id). The orchestrator closes after merge.

- Disposition marker: live-auth-owed - the outside-site and other-organization 404 on the board and review list and the daily past-end alerts to the site Supervisors are proven by integration tests only; the live E2E exercised the board for an in-site user. Owed: a live check with an out-of-site user and a Worker-driven past-end alert.
