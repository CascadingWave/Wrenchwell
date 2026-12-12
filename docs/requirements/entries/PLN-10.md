---
id: PLN-10
title: "Notifications for upcoming, overdue, escalation and schedule changes"
module: "Planning (PLN)"
priority: Must
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/grounding_B2.md row PLN-10; grounding_B1.md Q12; grounding_A.md section 5; Addendum v1 D13"
parent: "PLN-10 (Module B). Channels per WOM-33. Round R3."
decisions: ["Addendum D13", "D8", "PD12", "CSE-17", "CR-7"]
owner-overlap: "PMS-22 (reminder service), PLN-04 (break-in notice), PLN-02 (schedule changes), PMS-11 (overdue), WOM-33 channels"
screens: []
components: []
---

# PLN-10 - Notifications for upcoming, overdue, escalation and schedule changes

## Requirement

Full source text: "Notifications for upcoming due, overdue, escalation and schedule changes. A break-in notice fires only for a break-in as PLN-04 defines it; PMs generated after the freeze do not trigger one. Reminders use the expiry-and-reminder service (PMS-22)."

Screens: none new (notices appear in the existing in-app notification list and email; per-user preferences use the existing preferences page). Permission area: scheduling (recipients need scheduling.view at the site).

REUSE: `INotifier.NotifyAsync`, outbox delivery and dedupe key, notification types in `backend\src\Wrenchwell.Data\Seed\system-seed.json`, job host. NET-NEW: notification types for PM upcoming, PM overdue, schedule changed, break-in and regulated escalation; the digest builder; the CR-7 claim-send-record pattern for the new notice worker, so a restart or second worker never double-sends.

Decision (D13): email and in-app only, no push, no SMS. Notices are batched into one digest per recipient per day; only overdue regulated items and escalations go immediately and cannot be muted (WRQ-09, PLT-58). Dedupe key `type:record:window`. Recipients are active users with view at the site; a recipient who lost access is dropped; recipient addresses are never logged (CSE-17, listed under CO-4). Send time is evaluated in the site zone. Audit uses the notification delivery log; schedule moves and refusals are audited by PLN-02 (`scheduling.schedulechange.moved`, `.refused`). RS (disclosure).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: 40 generated orders must become one digest, not 40 pings [V].
- Marcus Delacroix [SME]: planners get schedule-change notices, but a PM generated after the freeze is not a break-in [V].
- Walter Fontaine [SME]: regulated overdue escalation is not optional [V].
- Priya Nair [SME]: restart-safe and idempotent; addresses never in logs [V CSE-17].
- Quiet hours: none in 1a, listed for Owner [U].

## Acceptance

### PLN-10-AC1: Idempotent nightly run

- **Given** the upcoming-due job runs twice for the same site date
- **When** both runs finish, including after a worker restart mid-run
- **Then** each recipient has one notice per dedupe key and none is duplicated

### PLN-10-AC2: Digest

- **Given** 40 PM orders generated for one technician in the same sweep
- **When** the digest is built
- **Then** the technician receives one digest listing 40 items, not 40 messages

### PLN-10-AC3: Regulated overdue cannot be muted (negative)

- **Given** a regulated PM overdue and a supervisor whose preference mutes PM notices
- **When** the sweep runs
- **Then** the supervisor is still notified immediately and the preference cannot mute it

### PLN-10-AC4: No break-in notice for generated orders

- **Given** a frozen week
- **When** the sweep generates a PM order into it, and a planner manually adds an unplanned order to the same week
- **Then** the generated order sends no break-in notice and the manual add does

### PLN-10-AC5: Recipients and logs

- **Given** a recipient who lost site access and another whose email address is on file
- **When** notices are sent
- **Then** the first receives nothing, and no log line (including failures) contains the address

### PLN-10-AC6: Isolation

- **Given** notices queued in organizations A and B
- **When** an A user opens notifications and requests a B notice id
- **Then** only A notices are listed and the B id answers 404

## Out of scope here

Push, SMS (1b and not planned); quiet hours.

## Open questions

- Quiet hours ruling.

## Test notes

backend: dedupe key, digest grouping, claim-send-record. integration: log scan, two workers.

## Progress note (Run 4 R3)

- Built in R3: AC1-AC3 and AC5 (idempotent reminder run, digest, regulated overdue cannot be muted, dropped recipients, no address in logs); AC6 rides on the existing notification inbox isolation. Tests: PmReminderTests, PmR3GapTests CO4_AC2. Remaining: AC4 (no break-in notice for generated orders versus a manual add) needs the schedule freeze and break-in notice, not built yet. Stays Open.

## Progress note (Run 4 R4)

- R4 adds the reminder max attempts, escalation repeat and digest hour. Remaining: AC4 (no break-in notice for generated orders versus a manual add) needs PLN-04 (Round R6). Stays Open until R6.

## Resolution (Run 4)

- Evidence: Run 4 round R6a (backend, frontend; the R6a commit) on branch feature/20261104-wrenchwell-run4. R3/R4 built AC1-AC3, AC5, AC6; R6a adds AC4: a PM generated into a frozen week sends no break-in notice while a manual add into the frozen week does (schedule_break_in to supervisors, once). Tests: FreezeTests (PLN10_AC4), PmReminderTests.
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).
