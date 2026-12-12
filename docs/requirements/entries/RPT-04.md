---
id: RPT-04
title: "Threshold alerts on KPIs"
module: "Reporting and KPIs (G) - KPI alerts"
priority: Should
phase: run6
slice: S5
status: Closed
resolved: 2026-11-09
resolution: "Run 6 R3, commits ee20b36 (backend) and the R3b commit (K311-K322): built and verified red then green (unit, structural, R3 integration, vitest, E2E run6-r3 4/4 with 0 failed requests per page; affected chains run6-r1, run6-r2 and Run 5 green). Partial items as written in the change set section 6 and the register (no PDF: print view and CSV; report exports above the queue threshold answer 422 export_queue_required). Disposition: resolved, integration and E2E verified."
source: "Business_Requirements/cmms-business-requirements-G-reporting-and-kpis.md:14 (RPT-04); cmms-phase-assignment.md:240; Runs/Run6/work/grounding_B.md section 3 RPT-04, section 4, section 6 gap 15"
parent: "RPT-04 (Module G). Round R3. PARTIAL by ruling: email is enqueued only (no outbound delivery beyond the org's own mail server)."
decisions: ["Addendum D9", "Addendum D5", "Addendum D4", "Addendum D8", "Addendum D12", "Addendum D21", "Addendum D26", "RS3", "RS9", "RS12"]
owner-overlap: "RPT-08 (KPI definitions and versions), RPT-14 (targets, trend, RAG), RPT-07 (snapshots and as-of), Run 4 notifications (INotifier) and automation (Modules.Automation), RPT-03 (scheduled delivery, R4)"
screens: ["scr-kpi-alerts"]
components: ["kpi_alert_rule (M069)", "KpiAlertEvaluator inside KpiSnapshotJob", "INotifier notification type kpi_alert", "ReportAccess gate for recipients"]
---

# RPT-04 - Threshold alerts on KPIs

## Requirement

Source text (G:14): threshold alerts on KPIs, for example overdue regulated inspections, critical spare stockout, PM compliance below target. RPT-04 supplies KPI triggers (the KPI crosses a target or threshold, with the KPI definition version); the rules engine (Module J, PLT-27) owns alerting and "no second alert mechanism in reporting" (grounding_B). Should (1a-S).

**Decision D9, followed.** `kpi_alert_rule` (KPI code, site or all sites, comparison, threshold, recipients users only, cooldown). It is evaluated by the nightly `KpiSnapshotJob` (D5; per-org advisory lock, heartbeat, idempotent per rule and period) right after the snapshot it reads is written. A firing creates an in-app notification and an ENQUEUED email through `INotifier` (recipients are users; mail leaves only through the org's own mail server outbox, never to a vendor or external address). Dedupe key per rule and period. **PARTIAL by ruling:** if the org has no mail server, the in-app notification is the whole delivery; nothing is sent outside the org (D25). No outbound HTTP (webhook event for KPI alert is PLT-30, R4).

**Rule model.** Fields: KPI code (from the RPT-08 library), scope (one site or all my sites; all = evaluated per site, one firing per site), comparison (`below`, `above`, `below_target`, `above_target`; the KPI's direction from its definition is shown beside the choice), threshold value (typed to the KPI unit; not used by the `_target` comparisons, which read the effective `kpi_target`, RPT-14), recipients (1 to 20 active users, users only: no free email address field exists), cooldown hours (rule-data default 24, minimum 1), state `Active | Paused | Retired`. The evaluation uses the KPI definition version in force for the snapshot period, and the fired notice names that version. Customer-set thresholds only; no benchmark values (DG2). Retire, never delete: no DELETE route, `retired_at`; no DELETE grant.

Examples mapped: overdue regulated items = KPI overdue (RPT-13 rule) with `above` 0 for regulated orders where RPT-09 exposes that cut; PM compliance below target = `below_target`; critical spare stockout = stockout count (RPT-12) with `above` 0, critical-parts only IF RPT-12 exposes the criticality cut, otherwise the whole stockout count (stated on the rule form, listed in the spec-accuracy note).

**Fire once per crossing.** Each rule keeps `last_state` (`ok` | `breached`) and `last_fired_at`. A firing happens when the state moves from ok to breached and the cooldown has elapsed; while breached no repeat is sent (re-arm only after one evaluation back in range). A period with no data (no denominator, no snapshot) leaves the state unchanged and is logged as skipped, never counted as breached or as ok. Idempotent: a re-run of the job for the same rule and period sends nothing twice (dedupe key `kpi_alert:{rule}:{site}:{period}`, D26 test).

**Recipient access, evaluated at fire time (RS3, D3, D12).** The job runs as a system actor which bypasses per-user access, so each recipient is evaluated explicitly through `IAccessEvaluator.ForUserAsync`: the recipient must hold `reports.view` and the KPI's source verb at the site, and `work_orders.view_costs` for a cost KPI. A recipient without access is SKIPPED and the skip is recorded in the event payload (count and user ids, no values). The notification carries KPI name, site, value, threshold or target, direction, version, as-of time and a sign-in link; it never carries rows. Creating or editing a rule needs `reports.edit`, and the editor must be able to see the KPI at that scope (an editor cannot alert on data the editor may not see); a cost KPI needs the editor's view_costs.

**Audit (D21).** D21 lists no alert events; this entry ADDS three to the `ReportingEvents` contract class and registry test (spec-accuracy note): `reporting.alert.saved` (create, edit, pause, resume; old and new values), `reporting.alert.retired`, `reporting.alert.fired` (rule, site, period, KPI value, threshold, version, recipients notified, skipped). Notification type `kpi_alert` is seeded in `system-seed.json` notification_types and notification_templates (needs a seed entry, grounding_A 3.5).

**Retention (RS9).** `kpi_alert_rule` retained, retire only (D21 does not list it; conservative: same as `kpi_target`).

REUSE (confirmed): `INotifier.NotifyAsync(NotifyRequest(TypeCode, RecipientUserIds, Data, SubjectRecordType/Id, DedupeKey, ...))` (`Notifications.Contracts/NotificationContracts.cs:8-39`) with outbox delivery (`Modules.Notifications/OutboxDelivery.cs:24`); the claim-row dedupe approach of `reminder_log` (`Hosting/ReminderJobs.cs`); `IAccessEvaluator.ForUserAsync` (`AccessContracts.cs:223-227`); Worker job list (`Hosting/OrganizationJobs.cs:31-60`). NET-NEW: `kpi_alert_rule`, the evaluator, scr-kpi-alerts, notification type. Grounding note: the Run 4 automation engine (`Wrenchwell.Modules.Automation`, internal actions only) is found on disk; D9 does NOT register a KPI trigger type there, which differs from G:14 and grounding_B gap 15; the alert reuses the notification outbox instead. Listed in the spec-accuracy note.

## SME lens notes

AI persona lenses, not experts. Tags: [V] read, [SME], [INF], [U].

- Raymond Guidry [SME]: an alert is a decision prompt, so each message says what crossed what, since when, with one link to the number's definition [INF].
- Marcus Delacroix [SME]: one alert per crossing; a nightly repeat of a known breach trains people to ignore the channel [INF].
- Walter Fontaine [SME]: an overdue regulated item alert is a reminder aid, not a compliance determination [V domain rule].
- Priya Nair [SME]: recipients are users, evaluated at send, so a removed person never receives a number [V D12 pattern].
- Cooldown, recipient cap and nightly timing are orchestrator defaults, to confirm. Nightly evaluation means an alert can lag a crossing by up to a day.

## Acceptance

### RPT-04-AC1: Create a rule and fire on crossing

- **Given** PM compliance snapshots for Site A of 92 percent yesterday and 78 percent tonight, a target of 85, and an Active rule `below_target` with recipients Planner P and Supervisor S
- **When** the nightly KpiSnapshotJob writes tonight's snapshot
- **Then** one in-app notification and one enqueued email per recipient state "PM compliance 78 percent at Site A is below the target 85 (definition version 1), as of <time>", `reporting.alert.fired` is audited with value, threshold, version and recipients notified, and `last_state` becomes breached

### RPT-04-AC2: Once per crossing, re-arm, cooldown

- **Given** the rule above stays at 76 percent the next night, then returns to 88, then drops to 80 within the 24 hour cooldown
- **When** the job runs on each night
- **Then** the second night sends nothing, the return to 88 re-arms the rule silently, the drop to 80 within the cooldown sends nothing, and after the cooldown a new crossing fires once

### RPT-04-AC3: Idempotent re-run

- **Given** the job ran for a period and is run again (a retry, a restart, or a second worker)
- **When** the rule is evaluated again for the same period
- **Then** no second notification or event is written (dedupe key per rule, site and period) and a worker holding the advisory lock is the only evaluator

### RPT-04-AC4: Recipient evaluated at send (negative)

- **Given** a cost KPI rule (maintenance cost above 40 000 USD), recipient R1 with view_costs at Site A, R2 without view_costs, and R3 who lost reports.view yesterday
- **When** the rule fires
- **Then** only R1 is notified, R2 and R3 are skipped and counted in the `reporting.alert.fired` payload, no value is sent to R2 or R3, and an editor without view_costs cannot create this rule (403)

### RPT-04-AC5: No data is not a breach

- **Given** a month with no closed work orders at Site B and a first-time-completion rule
- **When** the job evaluates the rule
- **Then** the state is unchanged, the evaluation is logged as skipped for "no data", and no alert fires and no 0 percent value is compared

### RPT-04-AC6: Users only, no external address (negative)

- **Given** the rule form and the API
- **When** a rule is posted with an email address, with a deactivated user, or with 21 recipients
- **Then** each is refused 422 (`recipient_not_user`, `recipient_inactive`, `too_many_recipients`), the form offers only active users, and no address is stored

### RPT-04-AC7: No mail server, still an in-app alert

- **Given** an organization with no outbound mail server configured
- **When** a rule fires
- **Then** the in-app notification is delivered, the email row is enqueued but marked undeliverable by the existing outbox path, nothing leaves the organization, and the page says "Email is not configured: in-app only" (PARTIAL by ruling)

### RPT-04-AC8: Permission, site and tenant (negative)

- **Given** a user without reports.edit, a user of organization B, and a Site A editor posting a Site B rule
- **When** each posts or requests a rule
- **Then** the first gets 403, B gets 404 for an organization A rule id, the Site A editor gets 404 for Site B, nothing is stored, and the isolation test for `kpi_alert_rule` has NC1_ and NC2_ with a failing negative control

### RPT-04-AC9: Pause, retire and sibling

- **Given** an Active rule and the existing PM reminder service
- **When** the rule is paused, resumed, then retired, and the reminder job runs the same night
- **Then** a paused rule does not fire, each change is audited as `reporting.alert.saved` or `reporting.alert.retired`, DELETE answers 405, and reminder notifications (`reminder_log`) are unchanged

## Out of scope here

Alerting through the rules engine as a trigger type (D9 chose the notification outbox), push webhooks and SMS, recipients outside the org, hourly or live evaluation, escalation chains, a PDF in the email (PARTIAL by ruling).

## Open questions

- Whether the KPI trigger should also be registered with the automation engine (lean: not in Run 6; a Developer note if the engine's trigger registry is cheap).
- Nightly latency (lean: accept; an "evaluate now" button needs the live KPI path of RPT-07).

## Test notes

unit: crossing and re-arm state machine, cooldown arithmetic, comparison by KPI direction. structural: alert events registered in ReportingEvents with the registry test, no literal threshold in rule-governed code, no HttpClient added, `kpi_alert_rule` has no DELETE grant. integration: every AC above, two-worker double run, recipient access matrix with a negative control, isolation class. e2e: create a rule, force a breach through seeded snapshots, read the notification.
