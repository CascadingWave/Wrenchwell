---
id: PEN-47
title: "Repeating timed entries inside one record, missed-entry reminder, addenda after close"
module: "Pack enablement (PEN, Module K)"
priority: Should
phase: run9
slice: "K"
round: "R6"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-K-pack-enablement.md K5 row PEN-47; CG-37; F6 HG10; HCF-23; grounding K5.md section PEN-47"
tag: NET-NEW
decisions: ["PK12", "Addendum D6", "Addendum D19", "Addendum D28", "Addendum D29", "Addendum D30"]
owner-overlap: "WOM-30 (addenda only after close), WOM-48 (inspection record, one reading per step, not reused), PEN-03 (minimum wait, R1) and PEN-34 (fire watch after hot work), PEN-13 pack records (R2), PMS-22 reminder claim, app.time_entry (labor timers, different thing)"
screens: ["Record detail: Timed entries panel with Add entry and Add addendum (existing detail pattern, work order and pack record detail)"]
components: ["TimedEntryService (Work module, new)", "app.timed_entry_plan", "app.record_timed_entry", "TimedEntryReminderJobs (Worker, new)", "record_is_closed function"]
---

# PEN-47 - Repeating timed entries inside one record

## Requirement

Full source text: "**Repeating timed entries inside one record.** A record (a fire watch log) holds timed entries with a reminder when an entry is missed; entries are addenda only after close" Priority: Should (Later). Source: CG-37; F6 HG10; HCF-23. Open question: none.

## Grounding

Tag: NET-NEW. REUSE: the seal-on-close and addendum pattern, the reminder claim table, the Worker job pattern, the site time zone. NET-NEW: the entry store, the plan of expected entries, the missed-entry job.

- Different things that already exist: `app.time_entry` (M039:74; labor timers, "one running timer per user"); `app.work_order_addendum` (M042:67) and `app.inspection_addendum` (M051:339), the after-close correction pattern K wants for "entries are addenda only after close"; `app.reminder_log` claim table (M048:46) and `ReminderService` thresholds. No repeating interval entry store exists (K5.md).
- Seal recipe: M038 `tg_work_order_child_sealed` (children of a closed order are sealed; addendum is the only path after close).
- Reminder claim: `INSERT ... ON CONFLICT ON CONSTRAINT uq_reminder_log_dedupe DO NOTHING` (InsuranceReminders.cs:87-89; InventoryR4Jobs.cs:310-312); item_type CHECK widened per run (M066:26-29); `reminder_log` has `due_local_date`, `local_day`, `recipient_user_id`, `site_id` (M048:46-60).
- Jobs per organization: `OrganizationJobs.cs` one line per static job class; `PermitExpiryJobs.cs` (R3bJob.RunAsync) is the model.

SAF findings:
- SAF-47a: K cites WOM-48 (inspection record) as the home; an inspection record is one row per run with one `inspection_reading` row per step (insert-only, `uq_inspection_reading_step`), so repeating entries need a new child table, not extra readings. This entry does not touch `inspection_reading`.
- SAF-47b: ReminderService items are PM, clock and inspection; a missed-entry reminder needs a new item type and a "next expected at" per record, which the plan table holds.
- Dependency: the parent record types in this run are work orders (built) and pack records (PEN-13, Round R2). The parent-kind list is closed and widened by a later reviewed change.

## Design

Approach (D19, D6): additive tables, deterministic code, no pack branch; the schedule is data on the plan.

New table `app.timed_entry_plan` (new migration, number assigned at build; M080 recipe, no DELETE): `org_id, id, parent_kind text CHECK IN ('work_order','pack_record'), parent_id uuid, site_id uuid, started_at timestamptz NOT NULL` (an instant), `interval_minutes integer CHECK BETWEEN 1 AND 1440`, `slot_count integer CHECK BETWEEN 1 AND 500`, `grace_minutes integer DEFAULT 5 CHECK BETWEEN 0 AND 120`, `remind_user_id uuid NULL` (else the site supervisors), `state text CHECK IN ('running','completed','ended_early')`, `ended_at`, audit columns. Slot k (1 to slot_count) is due at `started_at + k * interval_minutes` in absolute time (never wall-clock arithmetic), so a daylight-saving change neither adds nor removes an interval; times are shown in the site zone. One running plan per parent and `plan_key` (a text label such as "fire_watch", unique among running plans of a parent).

New table `app.record_timed_entry`: `org_id, id, plan_id, slot_no integer NULL` (null for an unscheduled entry), `due_at timestamptz NULL`, `occurred_at timestamptz NOT NULL`, `recorded_at timestamptz NOT NULL` (server time, the time of record), `entered_by uuid NOT NULL`, `note text`, `timeliness text CHECK IN ('on_time','late','unscheduled')`, `is_addendum boolean DEFAULT false`, `addendum_reason text NULL`, audit columns. `ck_record_timed_entry_addendum CHECK (is_addendum = (addendum_reason IS NOT NULL))`. Unique `(org_id, plan_id, slot_no) WHERE is_addendum = false AND slot_no IS NOT NULL` (one primary entry per slot). Composite FKs carry org_id; the table is frozen after insert (WW003, no UPDATE of content). An entry is `on_time` when `recorded_at <= due_at + grace`, otherwise `late`; a late entry is accepted, never refused, and never backdated.

Addenda only after close: function `app.record_is_closed(parent_kind, parent_id)` reads the parent's status (work order closed or the pack record's closing status per PEN-13) and trigger `tg_record_timed_entry_guard` on insert refuses a non-addendum entry when the parent is closed (WW001, constraint `ck_record_timed_entry_closed_needs_addendum`) and refuses an addendum while the parent is open. The addendum needs a reason (3 to 400 characters) and uses the same permission as the parent's existing addendum route. When a parent closes with slots unmet, the plan becomes `ended_early` and unmet slots are never reminded after close; an addendum may still add the missing slot entry by slot number.

Worker job `TimedEntryReminderJobs` (static class in Hosting, one line in `OrganizationJobs.cs`, idempotent every cycle): for each running plan, every slot whose `due_at + grace` has passed with no primary entry is claimed in `app.reminder_log` (item_type `timed_entry` added to the CHECK and to `ReminderItemTypes`, M066 pattern; item_id the plan id, threshold `slot-<n>`, due_local_date the site-local date of the slot) and one notification goes to `remind_user_id` or the site supervisors; the slot is marked missed by an audit event, not by changing an entry. The plan becomes `completed` when its last slot is recorded or passed.

Endpoints (permission reuses the parent's edit right: `work_orders.edit` for a work order; the PEN-13 pack record edit right for a pack record): `POST /records/{kind}/{id}/timed-plans` (start), `GET /records/{kind}/{id}/timed-entries`, `POST /records/{kind}/{id}/timed-plans/{planId}/entries` (record, slot given or next open slot), `POST .../entries/addendum` (after close, reason required), `POST .../timed-plans/{planId}/end` (end early with a reason). Error codes: `timed_plan_running` (409), `timed_entry_slot_taken` (409), `record_closed_addendum_only` (422), `addendum_reason_required` (422), `record_open_no_addendum` (422), `timed_plan_not_found` (404).

Audit events (same transaction): `records.timedentryplan.started`, `records.timedentry.recorded`, `records.timedentry.addended`, `records.timedentry.missed` (system actor, written by the job once per slot), `records.timedentryplan.ended`. Retention record types: `timed_entry_plan` and `record_timed_entry`, both with `follows` the parent where it is a work order (`follows_column` via the plan) and `purge: false`; registered in `system-seed.json`; catalog rows in `SchemaCatalogExtras`. Export: both tables included automatically; they follow the parent's legal hold.

Screens: a Timed entries panel on the existing work order and pack record detail (slot table with due time in the site zone, status on time, late, missed, add entry box, addendum box after close). Strings in a lazy file (D27).

Protected attributes: none; AI has no write path to entries (D30 stated: entries are people's observations).

RS: tenant isolation (two new tables; the parent's site scope applies), audit (five events), retention and export (two new types, follow the parent). No role or signature change.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.

- Walter Fontaine [SME]: a fire watch log with a gap is the finding an inspector writes; the reminder must go to a named person within minutes, and a late entry must read as late, not as on time [SME].
- Rosalie Thibodeaux [SME]: she logs the watch on a phone every 30 minutes; one tap per slot with the due time already filled, and a skipped slot must not make the screen refuse the next one [INF].

## Acceptance

### PEN-47-AC1: a plan creates slots and entries record against them

- **Given** open hot-work order HW-2231 at the Baton Rouge plant (America/Chicago) and a plan "fire_watch" started 2026-03-10 13:00 local with interval 30 minutes, 4 slots, grace 5 minutes
- **When** the watcher records entries "no smoldering, checked west dock" at 13:31, 14:02 and 14:29 local
- **Then** slots 1 to 4 are due at 13:30, 14:00, 14:30 and 15:00 local; the 13:31 entry is `on_time` (within grace), the 14:02 entry is `on_time`, the 14:29 entry is `on_time`; each stores recorded_at as server time; slot 4 stays open

### PEN-47-AC2: a missed entry sends one reminder and a late entry reads as late

- **Given** the plan of AC1 with no entry for slot 4 by 15:05
- **When** the Worker job runs at 15:06, again at 15:10, and the watcher records slot 4 at 15:20
- **Then** the first run claims one `reminder_log` row (item_type `timed_entry`, threshold `slot-4`, due_local_date 2026-03-10) and notifies the site supervisors once and writes `records.timedentry.missed`; the second run sends nothing (dedupe); the 15:20 entry is stored with timeliness `late`, never refused or backdated; the plan becomes `completed`

### PEN-47-AC3: after close, entries are addenda only

- **Given** HW-2231 (entries of AC1 for slots 1 to 3) closed at 14:45 with slot 4 unmet, so the plan is `ended_early`
- **When** a user posts a normal entry for slot 4 after close, then an addendum without a reason, then an addendum with the reason "fire watch log sheet found, entry omitted from the system"
- **Then** the answers are 422 `record_closed_addendum_only` "This record is closed. Add an addendum with a reason.", 422 `addendum_reason_required` "Give a reason of at least 3 characters.", and success: the entry is stored with `is_addendum` true and the reason, `records.timedentry.addended` is written, and the original record text is unchanged; an addendum on an open record is refused with 422 `record_open_no_addendum`

### PEN-47-AC4: daylight-saving change keeps real intervals

- **Given** a plan started 2026-03-08 01:30 America/Chicago (the clock moves from 02:00 to 03:00 that night), interval 60 minutes, 2 slots
- **When** the slots are computed
- **Then** slot 1 is due 03:30 local (CDT) and slot 2 04:30 local, each exactly 60 real minutes apart; no slot falls on the nonexistent 02:30

### PEN-47-AC5: tenant isolation with a negative control

- **Given** organization A with plan and entries on HW-2231 and organization B with its own order
- **When** a user of B lists `GET /records/work_order/{HW-2231 id}/timed-entries`, posts an entry to A's plan id, and runs its own job cycle; and a user of A who works only at the Shreveport plant requests the Baton Rouge order's entries
- **Then** each request answers 404 `timed_plan_not_found` (or the parent's 404) with the same body as an unknown id and B's job never claims A's slots; control (NC1_, NC2_): the owner context reads and writes A's entries and is not refused

### PEN-47-AC6: audit in the same transaction

- **Given** the entry of AC1 at 13:31
- **When** the audit writer is forced to fail, then succeeds
- **Then** on failure no entry row exists; on success `records.timedentry.recorded` carries the plan, slot, actor and timeliness, and a started plan wrote `records.timedentryplan.started` in the same transaction as the plan row

### PEN-47-AC7: concurrency and idempotency

- **Given** two Worker instances and two devices submitting slot 2 at once
- **When** both run
- **Then** exactly one `reminder_log` claim and one reminder exist per missed slot; exactly one primary entry exists for slot 2, the other device gets 409 `timed_entry_slot_taken` with the stored entry; a second plan with the same key on the same record while one is running answers 409 `timed_plan_running`

## Deferred

The minimum-wait rule that blocks closing the permit or order before the last slot (PEN-03, Round R1, and PEN-34 in R5) is not built here; this entry supplies the entries and the reminder. A device-side offline queue for entries waits for Run 8 (D26).

## Resolution (Run 9 R6)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 7aa9047d (QA, before the code; WIP d89cf392); code 6200dda0 and e30c2845 (M100 and the R6 backend), 45c70b07 and dd07ffb1 (screens), dccd6bbe (QA fixes of its own red tests).
- Suites: unit 2211/2211; structural Run9RoundR6 64/76 red -> 76/76, regression slices 138/138, 19/19, 101/101; integration R6 120/120 red -> every R6 class green (Checklist 15, PartCheck 10, Coupling 7, Validity, Instrument, TimedEntry 10, Sweep 2, Isolation 61), regression Checklist|Step 213/214 (the then test-side PEN44_AC3, fixed), Timeline|Meter 65, Calibration|Instrument|Inspection 73, Part|Stock|Inventory|Purchas 268/270 (the two then test-side PEN46 tests, fixed), Reminder|Notification 51, Isolation 1527, Run9.R5|R5Fix|R5K684 82; frontend R6 specs 18 red -> 19/19, full 2021/2021; ng build initial 599.00 kB of 600 kB; E2E run9-r6 first pass 3/3, then 3/3 twice; route sweep 2/2 (staff 104/112, operator 10/11, 0 errors); run9-r1..r5 + assets-r4 + locations-r4 21/21 (covers the E2E owed since R5-FIX and K684); 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Couplings, derived validity, limit sets, instruments, part checks and timed entries are RS for Scott (Gate 5: K704-K716). Deferred UI recorded in finding R9-F21. The orchestrator closes after merge.
