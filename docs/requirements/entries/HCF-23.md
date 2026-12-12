---
id: HCF-23
title: "Fire watch log: timed entries on the impairment, append-only, reminders at the licensee's interval"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Should
phase: run13b
slice: "F6"
round: "R2"
status: Resolved
source: "F6 file row HCF-23 (H-C); grounding G3 (HCF-23); Addendum HR11; HD4"
tag: REUSE
decisions: ["HR11", "HR15", "HD4", "D8 (no SMS)", "WOM-30"]
owner-overlap: "HCF-22 (response starts the plan), HCF-24 (restoration ends it), HCF-29 (offline entry), HCF-40 (R4 packet lists the log), HCF-42 (R4: addenda only)"
screens: ["healthcare/impairments/:id (fire watch log)"]
components: ["TimedEntryService (StartAsync, RecordAsync, AddendumAsync, EndAsync)", "TimedEntryReminderJob", "facade routes /healthcare/impairments/{id}/fire-watch...", "timed entry optional area (M272)", "pack_setting healthcare.fire_watch_interval_minutes"]
---

# HCF-23 - Fire watch log

## Requirement

**Fire watch log.** When the response is a fire watch, a log of timed entries is kept on the impairment: person, area, time, observation. Entries cannot be edited or deleted; a correction is an addendum entry. The product does not set a patrol interval or a watcher qualification because the collected source states neither; the licensee may set a reminder interval as its own data. The log appears in the packet. Acceptance (F6): given a fire watch in progress with a reminder every 60 minutes set by the licensee, when 60 minutes pass with no entry, then the named role is notified once per missed interval. Priority: Should (Pack-1; HD4). Source: 482.41(b)(8)(ii) (a fire watch is required; no log content stated); PMS-22. Open question: what a real fire watch log looks like and who signs it.

## Grounding

Tag: REUSE. F6 core gap HG10 (repeating timed entries inside one record) is stale.

- Run 9 R6 `TimedEntryService` is for "a fire watch, a gas test ... on a work order or a pack record" (`Work/TimedEntries.cs:15-31`). `StartTimedPlan(PlanKey, StartedAt, IntervalMinutes, SlotCount, GraceMinutes, RemindUserId)` (`Work.Contracts/WorkR6Contracts.cs:110`); limits interval 1 to 1440, slots 1 to 500, grace 0 to 120 (`TimedEntries.cs:348-356`); slot due = start + n x interval in real minutes, DST-safe (`:243`); entry `(SlotNo, OccurredAt, Note)` (`WorkR6Contracts.cs:112`); `on_time` to due + grace else `late`; two devices one slot is 409 `timed_entry_slot_taken`; a closed parent takes an addendum with a reason (`AddTimedAddendum`, `WorkR6Contracts.cs:114`); DB guard `tg_record_timed_entry_guard`; audited.
- Missed-slot reminder `TimedEntryReminderJob` (`TimedEntries.cs:372-446`): one claim per plan slot in `reminder_log` (`item_type timed_entry`, `M129:55`), wired `Hosting/OrganizationJobs.cs:58`.
- Routes `Api/Endpoints/R6Endpoints.cs:88-106` require the WORK-ORDERS area; the service checks the parent per kind. A healthcare facade is needed so the healthcare verb and the healthcare 404 apply.
- Gap: the entry is note text plus recorded-by and times, no person or area fields; the interval is a request parameter, not licensee data; slot count max 500; whether closing a record ends plans is not verified.

## Design

- Recording the response `fire_watch_established` starts the plan in the same request through `TimedEntryService.StartAsync("pack_record", id, ...)` ONLY when `healthcare.fire_watch_interval_minutes` is set (no shipped number); interval from the setting, `SlotCount` 500, `GraceMinutes` 0, `RemindUserId` = `carried_out_by`. With no interval set: no plan, no reminder, the screen says "no reminder interval set by the licensee" (a fact).
- Facade routes `/healthcare/impairments/{id}/fire-watch`, `/fire-watch/entries`, `/fire-watch/entries/addendum`, `/fire-watch/end` (`healthcare.create`, operation id); each resolves the impairment first (404 for a foreign or invisible id) and delegates.
- Optional `area` (text <= 120) added to the entry (M272, write-once); the observation is the existing Note; the person is the recorded-by user. No invented form, interval or qualification (HR11).
- Append-only is DB-enforced; correction = addendum entry with reason. A closed record takes addenda only. The final-sign hook and the restoration entry end the plan explicitly.
- Audit `healthcare.firewatch.plan_started`, `healthcare.firewatch.entry_recorded`, `healthcare.firewatch.plan_ended`.
- Plans longer than 500 slots need a renew action (open point O3 of the spec).

## SME lens notes

AI persona lenses, not experts. Life-safety lens: a fire watch log is a Should because the source requires a fire watch and no log content; a product that invented a form could mislead [SME, HD4]. Planner lens: reminders at the licensee's interval only; no default patrol timing [SME]. A real healthcare practitioner must confirm the log content.

## Acceptance

### HCF-23-AC1: a missed interval reminds once
- **Given** `healthcare.fire_watch_interval_minutes` 60 set by the licensee, a response `fire_watch_established` recorded at 2027-06-15 18:20 with `carried_out_by` Dana Ortiz, and no entry
- **When** time passes to 19:20 and 19:25 (slot 1 due 19:20, grace 0), then to 20:21
- **Then** Dana is notified once for slot 1 (not again at 19:25) and once for slot 2 at 20:21, each with one `reminder_log` claim, and the plan is `running`

### HCF-23-AC2: entries are append-only; a correction is an addendum
- **Given** an entry for slot 1 by Dana at 19:15, area "East Wing level 3 corridor", note "No smoke, doors latched"
- **When** Dana tries to change the note, tries to delete it, then posts an addendum "Area should read level 4 corridor" with reason
- **Then** the edit and the delete are refused (DB guard, 409 or 422), the original entry is unchanged, the addendum is added as a separate row with its reason, and the log shows both

### HCF-23-AC3: no interval set: no plan and no invented number
- **Given** the pack on and `healthcare.fire_watch_interval_minutes` unset
- **When** Dana records the response `fire_watch_established`
- **Then** the response is stored, no timed plan and no reminder exist, the screen says "no reminder interval set by the licensee", and no interval, qualification or form text appears

### HCF-23-AC4: restoration ends the plan; two devices one slot (replay)
- **Given** a running plan, and two devices posting slot 3 at once
- **When** both post, then the restoration entry is recorded
- **Then** one entry exists for slot 3 and the other gets 409 `timed_entry_slot_taken`, the plan ends with reason "restored", no reminder is sent after it, and `healthcare.firewatch.plan_ended` is audited

### HCF-23-AC5: isolation with a control (negative)
- **Given** Alpha's fire watch log and Nadia Cole of Bravo
- **When** Nadia posts an entry through the facade and through `/records/pack_record/{id}/timed-plans/{planId}/entries`
- **Then** both answer 404 with the same body and nothing is written; control: Dana (Alpha) posts and gets 201

## Build notes (Run 13b R2)

Resolved in round R2 (commits 95521796 red-first tests, 8bdbb7ac code, and the R2 close commit with the QA-R2 defect fixes D1 to D7 and M260); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR2*Tests.cs, Tests.Structural/Run13bRoundR2Tests.cs and Tests.Unit ImpairmentElapsedMathTests. Forks F1525 to F1548 in the run status file.
