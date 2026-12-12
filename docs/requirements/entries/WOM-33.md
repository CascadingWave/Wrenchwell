---
id: WOM-33
title: "Notifications for work orders: email and in-app (33a); push is 1b (33b)"
module: "Work orders (WOM)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R3 (tests 33e203b, 3c5e929; code 3114b11, 55571c0, R3 close commit); integration Run3 708/708 + link limits, E2E run3-r3a, run3-r3b green on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Business_Requirements/cmms-business-requirements.md line 101; PR03 1.2, 1.3; decisions D8, PD6; Run 3 Architecture Addendum D13"
parent: "WOM-33 (Module A), split into 33a (email and in-app, 1a, this entry) and 33b (push, 1b, not built). Depends on WOM-58, WOM-34, WOM-06, WOM-09, WOM-04, WRQ-08, WRQ-09."
decisions: ["D8", "D13", "PD6", "PD12"]
owner-overlap: "The Notifications module owns delivery, templates, preferences and quiet hours; WOM-33 owns the work order event types and recipients"
screens: ["scr-wom-detail", "scr-wom-my-work"]
components: []
---

# WOM-33 - Notifications for work orders: email and in-app (33a); push is 1b (33b)

## Requirement

Full source row text (Module A line 101): "Push, email and in-app notifications for assignment, status change, approval needed, overdue and emergency. Users set preferences and quiet hours; emergencies override quiet hours. **No SMS in Phase 1 unless the Orchestrator decides otherwise** (consent rules). **Phase:** email and in-app are 1a; push is 1b, together with the push and reachability model (PR03 1.3). Until push ships, emergency assignment in 1a uses email and in-app, so sites should not rely on a phone being checked."

This entry covers 33a, email and in-app. 33b, push, is 1b and is NOT built in this run; the release notes say that technicians receive email and in-app only. The existing notification screens (inbox, preferences with quiet hours, delivery log; features/notifications and shell/bell-panel.ts) host the settings; the work order screens (scr-wom-detail, scr-wom-my-work) show the notices' targets. Permission area: `notifications` (existing) for preferences; event recipients are resolved from `work_orders` roles.

REUSE (confirmed): `INotifier.NotifyAsync(NotifyRequest(TypeCode, RecipientUserIds, Data, SubjectRecordType, SubjectRecordId, DedupeKey))` in Wrenchwell.Modules.Notifications; `notification_type` seed rows with an `emergency` flag; `app.notification_template` with organization override; `app.notification_preference`; quiet hours (Policies.cs `QuietHours`); digest values none or daily; `escalation_rule` for the overdue and approval reminders [V grounding A section 7]. NET-NEW: work order notification types and templates (assignment, status change, approval needed, overdue, emergency), recipient resolution by the work order service (the notifier has no role resolver), the overdue job using the response clock (D13). Push and SMS: not built.

Decision: emergency types cannot be switched off and override quiet hours; non-emergency events in quiet hours are held, not dropped.
Decision (RS: disclosure): email bodies for internal comment events carry a link only, never body text (D11, R-8).
Decision: a retry of the same event does not send a second notice (dedupe key per event and recipient).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: with no push in 1a an emergency assignment can sit unseen; the release notes and the preference screen say so and sites need a phone fallback [V grounding B1].
- Walter Fontaine [SME]: unacknowledged safety requests escalate (WRQ-09) [V].
- Priya Nair [SME]: notices to a person are resolved by the service from their site scope; a user without access to the record gets no notice with record text [INF].
- Raymond Guidry [SME]: overdue lists should reach the supervisor, not only the assignee [INF].

## Acceptance

### WOM-33-AC1: Assignment notice by email and in-app

- **Given** a planner assigns a work order
- **When** the assignment is saved
- **Then** the assignee receives an in-app notice and an email through the organization's mail server, and one `notifications.notification.sent` delivery is logged per channel

### WOM-33-AC2: Quiet hours and emergency

- **Given** a user with quiet hours set and an assignment of priority Emergency and one of priority Routine during quiet hours
- **When** both events occur
- **Then** the Routine notice is held until quiet hours end and the Emergency notice is delivered at once

### WOM-33-AC3: Overdue and recipients (negative)

- **Given** a work order that passes its due date, a user without access to its site, and a user of organization B
- **When** the overdue job runs
- **Then** the assignee and the supervisor are notified once, the other two receive nothing and cannot open the notice target (404), and the job is idempotent per business date

### WOM-33-AC4: Push is not offered (33b)

- **Given** the preference screen
- **When** a user looks for a push channel
- **Then** none is offered and the screen states email and in-app only; no push code path runs

### WOM-33-AC5: Phone and slow link

- **Given** a technician on a 320 px phone on a slow link
- **When** they open the bell panel and a notice
- **Then** the notice opens the work order, a failed load shows Retry, and marking read is idempotent

## Out of scope here

33b push and its reachability model (1b). SMS (D8). Per-comment mention notices (WOM-58, R5 entry).

## Test notes

backend: recipients per event, dedupe key, quiet hours with a fake clock. api: 404 across organizations. e2e (@phone): bell panel. Seed JSON and template tests.
