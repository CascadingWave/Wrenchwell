---
id: REF-33
title: "Chaining: repair, initial and follow-up verification; no restart on a failed test"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R3"
status: Resolved
source: "F5 file row REF-33 (S84 84.106(e); S82 82.157(e); PMS-21); grounding G3 (REF-33); Addendum RR12"
tag: PARTIAL
decisions: ["RR12", "RR11", "RR17"]
owner-overlap: "REF-43 and REF-44 (R4: test entries and layouts), REF-45 (R4: outcome and plan clock), REF-30 (repair clock start), REF-48 (R5: inspection schedule starts at the follow-up pass)"
screens: ["Appliance clocks panel", "Exceedance record (R4)"]
components: ["ClockEventStarter (entry-event start, each_event)", "RefrigerantReviewSubjects (earlier-of rule)", "templates ref84.repair and ref84.followup", "pack_entry_added allow-list code"]
---

# REF-33 - Chaining

## Requirement

Closing a link starts the next link with its **own start event and own cap**. Repair to initial verification to follow-up verification: the 30-day (120) window runs from the exceedance for repairs and initial tests together; it **does not restart** when a test fails, because the source lets the owner make as many additional repairs and initial verification tests as needed within the applicable time period. The **10-day follow-up clock** starts from a **successful** initial test, or from the date the appliance reached normal operating conditions if it or a component was evacuated. When both dates exist the working default uses the **earlier**, the stricter reading [U]. A follow-up test that fails sends the chain back to repair; a later successful initial test starts a **new** 10-day clock, and the original window is not reset [U].

Priority (F5 file): Must (Pack-1)

Source (F5 file): S84 84.106(e); S82 82.157(e); PMS-21; SME:CL

Open question (F5 file): Does a failed follow-up restart anything? Which start when both apply? (Q2)

## Grounding

Tag: PARTIAL. The F5 wording ("closing a link starts the next") differs from the engine: work order clocks chain only at order close (`DeadlineClocks.cs:436-455`), subject clocks do not, and review tasks renew the same template. The REF successors start from different EVENTS (a test result), so R3 uses event starts, not `NextTemplateId` (F5-REF-33-1, supported in the manifest but unused by REF content).

- `repeat_event_policy each_event` makes each event a new start key (`ClockEventStarter.cs:~190`, reference `event:<code>:<audit id>`), which is exactly "each successful initial test starts a new 10-day clock; the original window is not reset" (RF5).
- F5-REF-33-2: the 30/120 window must not restart: satisfied by design when the window is ONE review task on the exceedance record and tests are entries; the only start mover is `CorrectFromEventAsync` (work order clocks only).
- F5-REF-33-3: "earlier of two dates" is a rule over two record fields: the hook picks `ReviewEventSubject.StartAt` (`Work.Contracts/ReviewR12Contracts.cs`), the allow-list cannot.
- F5-REF-33-4: one open review task per template and subject (`ux_review_task_open_subject`, `M086_ReviewTasks.sql:107`): a failed follow-up must close its task as "failed, back to repair" before the next one can start; a second pass while one is open is a no-op.
- Allow-listed events cannot start a clock from a pack record or entry event today (G3 section 1 item 3): R3 adds `pack_record` subjects and the codes `pack_entry_added` (`records.packentry.added`, verify existing code at build).

## Design

- `ref84.followup`: start code `pack_entry_added`, filter `{kind: "initial_test", status: "held"}`, policy `each_event`, 10 days, subject the exceedance record; start instant by the hook = earlier of the entry `occurred_at` (test date) and the entry field `normal_operation_date` when present.
- Repair clock `ref84.repair` is never moved by a test entry; satisfied by the follow-up pass (R4 calls the review-task port).
- A `followup_test` entry with status `failed` completes the follow-up task as failed (R4 REF-44 calls the port; contract H6) and leaves leaks as identified; no new repair window.
- Test statuses are top-level entry payload keys `kind` and `status` (pass = `held`), contract with R4.
- Audit: `workorders.clock.started` per follow-up clock; nothing new.
- Permissions: test entries are created by a person with `refrigerant.create` (R4); the starter only reacts.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette (counsel lens) [SME]: whether a failed follow-up restarts anything and which date wins are open questions; the data must let counsel change either without code [INF, U].
- Technician lens [SME]: I will run three initial tests in a week; the window must not move and the screen must say how many days are left on the original [INF].

## Acceptance

### REF-33-AC1: a failed initial test does not restart the window (source acceptance)
- **Given** an exceedance with start 1 Mar 2027, `ref84.repair` due 31 Mar 2027, and a test entry `initial_test` status `failed` on 13 Mar 2027 (day 12)
- **When** a new repair is done, and a successful initial test (status `held`) is entered with date 21 Mar 2027 (day 20)
- **Then** the repair clock still ends 31 Mar 2027; a `ref84.followup` clock starts 21 Mar 2027 with due 31 Mar 2027 (day 30); the failed entry started nothing

### REF-33-AC2: the earlier of two dates starts the follow-up clock
- **Given** an initial test entry `held` dated 21 Mar 2027 with `normal_operation_date` 18 Mar 2027
- **When** the starter processes the entry
- **Then** the follow-up clock starts 18 Mar 2027 and is due 28 Mar 2027; with `normal_operation_date` 24 Mar 2027 it starts 21 Mar 2027

### REF-33-AC3: a failed follow-up sends the chain back, a later pass starts a new clock
- **Given** the AC1 follow-up clock and a `followup_test` entry with status `failed` on 27 Mar 2027
- **When** the follow-up task is closed as failed (R4) and a new successful initial test is entered on 29 Mar 2027
- **Then** the first follow-up clock is closed "failed, back to repair"; a second `ref84.followup` clock starts 29 Mar 2027 due 8 Apr 2027; the repair clock is unchanged at 31 Mar 2027 and breaches on 1 Apr if still open, staying open and visible

### REF-33-AC4: a second pass while a follow-up is open starts nothing
- **Given** an open follow-up clock and another successful initial test entry
- **When** the starter processes it
- **Then** the unique open-task conflict counts as done, no second clock exists and no error is written

### REF-33-AC5: permission and actor (negative)
- **Given** a rule, an import row and an AI session, and a user without `refrigerant.create`
- **When** each tries to add a test entry with status `held` to the exceedance record
- **Then** all are refused (403 `regulated_action_person_only` or 403) and no clock starts; Luis Ortega with `refrigerant.create` succeeds (NC1, NC2)

### REF-33-AC6: cross-organization isolation
- **Given** Alpha's exceedance record and a Bravo user
- **When** Bravo adds an entry to Alpha's record id or reads its clocks
- **Then** both are 404 with the same body as a missing id; no Bravo clock starts

### REF-33-AC7: replay and concurrency
- **Given** the same test entry event processed five times and two workers racing
- **When** the starter runs
- **Then** exactly one follow-up clock exists per successful initial test entry (reference `event:<code>:<audit id>`), duplicates counted as done

## Deferred

Entries, layouts, outcome state and the plan clock after a failed outcome are R4 (REF-43 to REF-45). The inspection schedule that starts at the follow-up pass is R5 (REF-48).
