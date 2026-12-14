# Run 4 - Threat model: automation rules, the system actor, PM import and export, reminder digests

**Date:** 2026-11-06 (round R8 docs, CO-6 AC6). **Applies to:** build at `5c42baf` (R7 close). Projects (R8, WOM-61 to
63) are not covered here; their exports (`projects.export.created`, Addendum A2) are to be added at R8 close. The Run 1
and Run 2 summary is [threat-model.md](threat-model.md) and Run 3 is [run3-threat-model.md](run3-threat-model.md). Their
controls (row-level security, audit chain, retention guard, CSRF, sessions, site scope) apply to every Run 4 table and
route. Every Run 4 table has a composite key with `org_id`, RLS ENABLE + FORCE, and no hard delete; the automation run
log is the one exception, and it can only be purged through the retention engine (M055, D25).

STRIDE: **S**poofing, **T**ampering, **R**epudiation, **I**nformation disclosure, **D**enial of service, **E**levation
of privilege. Fork numbers (K1 to K153) point to `docs/requirements/run4-decision-register.md`. Decisions D1 to D27 and
amendments A1 to A8 point to `docs/architecture/Wrenchwell_Run4_Architecture_Addendum_v1.md`. "RS" marks a ruling for
Owner: the conservative option was taken. These are AI-persona leans, not an expert or compliance sign-off.

## 1. Automation rule engine (PLT-55 to PLT-61, Addendum D14)

The smallest engine was built. A rule is one trigger event, AND-only conditions over an allow-list, and at most 3
ordered actions: notify, assign to a team or queue, set an allow-listed field, or create a Draft work order from a
template. There is no webhook, no status change, no script, no OR and no nesting (K134, K135). The code is in
`backend/src/Wrenchwell.Modules.Automation/`: `AutomationEngine.cs`, `AutomationEvaluator.cs`,
`AutomationActionExecutor.cs`, `AutomationRuleValidation.cs` and `AutomationService.cs`. The schema is M055.

| | Threat | Control as built | Evidence |
|---|---|---|---|
| T | A rule changes a regulated record or a legal hard stop | Deny list in code and in SQL. A rule never signs, approves, certifies or closes a record, and never changes a status. It cannot act at all on regulated records (regulated work order types, regulated closeout levels, sealed records, inspection instances, regulated PM schedules and cycles) except to notify: such runs are `skipped` `denied_regulated`. It cannot alter a deadline clock or due date, cannot delay a safety escalation, and never lowers priority on a safety-flagged order (`denied_safeguard`). Enforcement split (Gate 4 G4-B4): action kind and set_field field allow-list in SQL (M055 `ck_automation_rule_version_actions`, M057 `ck_automation_rule_version_set_field`: a set_field names only `priority`); targets and safeguards in code, re-checked against freshly read facts before every attempt and before each non-notify action (G4-B3). An audit entity type the evaluator does not know is treated as regulated (fail closed, G4-B10) | K138; `AutomationEvaluator.cs`; `AutomationActionExecutor.cs`; M055; M057; `AutomationEngineTests`; `Gate4Stream2Tests` |
| T | A loop: rule A's action fires rule B, which fires rule A | Every run carries `caused_by_run_id`, `chain_rule_ids` and `depth`. A rule never executes on a chain that contains itself (`loop_blocked` `self_chain`), and depth at or above `depth_cap` (rule data, 3) gives `loop_blocked` `depth_cap`. The database is a backstop: a pending or executed run's rule cannot be in its own chain (WW001) | K136; M055 `tg_a_automation_run_state`; `AutomationEngineTests` loop cases |
| D | A rule storm floods notifications or work orders | Per-minute rate caps per tenant (`tenant_rate_per_minute` 20) and per rule (`rule_rate_per_minute` 10) give `throttled` rows, which are never replayed, and one `automation_throttle_alert` per window. There is a cooldown per (rule, record). Create-work-order is deduplicated per (rule version, origin record, template). Retries are limited (`retry_limit` 3, `retry_backoff_seconds` 60), then the run is `failed`. Rule data is `automation.engine` v1 (orchestrator default 2026-11-06, to confirm) | K132, K135, K136 |
| D, T | A misbehaving rule set must be stopped at once | Tenant kill switch (`automation.administer`, reason required). While paused, the next cycle evaluates nothing, events are dropped (the cursor advances; they are not replayed after resume) and ONE note row is written per pause period (`skipped` `engine_paused`). Audited `automation.engine.paused` / `.resumed`; administrators are notified. Per-rule disable is the narrower switch. Runbook: [../runbooks/automation-kill-switch.md](../runbooks/automation-kill-switch.md) | K136; M055 `automation_engine_state`, `ux_automation_run_pause_note` |
| E | A rule acts outside the sites or rights of the person who switched it on | See section 2. Actions are bounded by the enable snapshot | K7, K137 |
| T | An edited rule silently changes behaviour | Versions are immutable (insert-only, M055). An edit of an enabled rule creates a new version that does NOT run until it is enabled again; the old enabled version keeps running. Every run records the version it ran. Rules always save disabled (RS) | K136 |
| T | A test of a rule changes real data | The dry run (`POST /api/v1/automation/rules/{id}/test`) evaluates the current version against a real past event or a chosen record. It writes ONLY a `dry_run` run row (the would-be actions are kept in `result`) and the audit rows `automation.rule.tested` and `automation.run.dryrun`. It sends no notification, creates no order and changes no field | K139; `AutomationRuleTests` |
| T | Imported records trigger mass actions | Import events are skipped (`import_excluded`) unless the version sets `include_imports` (default false) | K136 |
| I | Rules in one organization see another organization's events | The event feed (`automation_cursor`, audit sequence) is read per organization under RLS. A tenant A rule never fires on tenant B events (isolation test) | K136; `R7IsolationTests` |
| I | A notify action discloses a record to someone who may not see it | Recipients who cannot view the record are dropped. Templates use allow-listed placeholders only. Failure notices go to administrators only | K135, K146 |
| R | A rule's action cannot be traced | Every run (executed, skipped including `conditions_false` and `denied_*`, throttled, loop_blocked, failed, dry run) writes a run-log row AND its `automation.run.*` audit event with actor kind `rule`. Rule events (created, edited, enabled, disabled, retired, tested) carry the human actor | K140, K146; `R7SiblingTests` |
| I | Outbound calls carry data out | No egress: no webhook action exists, and the Worker, Scheduling and Automation additions contain no HTTP or SMTP client (structural no-egress test; PLT-04). Mail goes only through the existing outbox to the licensee's SMTP server ([egress.md](egress.md)) | D27; Structural `Run4RoundR7Tests` |
| E | Who may automate | `automation.*` is Administrator only by default; the Auditor has `automation.view`. Field roles get 404 on every automation route. An organization-wide rule needs the all-sites grant (403 `rule_scope_all_sites`) | K131, K146 (RS) |

Retention: rules and rule versions are retained. `automation_run` and `automation_run_action` can be purged after
`runlog_retention_days` (400), only through the retention engine (`rules.tg_guard_retention_delete`); the audit rows are
kept. A run that created a work order is never stamped for purge, so it is kept with the order (K132, K145, RS).

Known gaps (Tier 2, listed for Gate 4): no meter-threshold trigger (no source event; PLT-56 AC2 open); rules reference
teams, roles and templates by id; no dry run over a period; the run log shows the first 200 rows without paging.

## 2. The system actor (PLT-60, forks K7 and K137)

| | Threat | Control as built | Evidence |
|---|---|---|---|
| S | A rule action looks like a person's action | Actions run as the system actor with `ActorKind.Rule` (audit `actor_kind` `rule`, M046 widened the CHECK). The actor name is "Rule R-0007 <name>", and the run id is the provenance in the audit row's existing hashed `request_id` and `client_operation_key` ("automation_run:<run id>") columns. A work order created by a rule has `source` `rule` and `created_by_rule_run_id`; a CHECK ties the two together (M055). A structural test asserts that no rule path passes a human user id into a service call | `SharedKernel/Core.cs` `ActorKind.Rule`; `AutomationActionExecutor.cs`; M055 `ck_work_order_rule_provenance` |
| E | System actor means all sites | `IsSystem` normally grants every site, so the engine itself enforces scope before every read and write. The record's site must be inside the rule's sites (`denied_scope`), and the person who last ENABLED the rule must have held the needed verb at that site, as recorded in the enable snapshot (`enabled_by`, `enabled_snapshot` on `automation_rule`; otherwise `denied_permission`). A rule can never do more than its enabler could. A deactivated creator does not stop the rule (spec 6.6); an administrator disables it (RS) | K7, K137; M055 enable snapshot columns |
| E | A rule approves its own (or any) order | The system actor never approves. A PM-generated or rule-created order that needs approval stays Pending approval for a person (D2, K9) | `WorkOrderGeneration.cs`; CO-6 AC4 seed walk |
| R | Other system work is attributed to rules | The PM sweep, reminders and inspection follow-ups run as `system_job`. Only rule actions use `rule`. A PM CSV import keeps the committing user as the audit actor with source `import_batch`; `created_actor_kind` `import` is a record-only value, not an audit actor kind (K65) | `ActorKinds` in `Core.cs` |

## 3. PM import and export (PMS-18, D22, forks K61, K69, K70) and other Run 4 exports

| | Threat | Control as built | Evidence |
|---|---|---|---|
| T | A bad file damages schedules | Two steps. `POST /api/v1/scheduling/pm/import/preview` is a dry run: it writes NOTHING except a `pm_import_batch` row in state `previewed`, holding the report and the validated plan (no file content is stored). `POST .../import/{batchId}/commit` replays that plan in one transaction, all or nothing, and a second commit answers 409. The batch is limited to `import_max_rows` (5000). Updates need `scheduling.edit`, creates `scheduling.create` | `PmScheduleImport.cs`; M049 |
| E | Import bypasses change control | A row that touches a protected attribute of an existing PM becomes a `pm_change_proposal` ("pending approval"), which a different person approves | K61 |
| T | Spreadsheet formula injection in exported or error-report cells | The server writes every CSV (`SharedKernel/CsvText.cs`). Cells starting with `=`, `+`, `-`, `@`, tab or CR get a leading apostrophe. This applies to the PM export, print and backlog CSV, break-ins CSV, inspection export and automation run log | `CsvText.cs`; `PlanningPrint.cs`, `PlanningFreeze.cs`, `AutomationRunLog.cs` |
| I | Exports leak data from other sites | Every export is site scoped like its screen. `scheduling.export` (Auditor and Supervisor, A1) covers schedule and PM exports. The run log CSV needs `automation.view` (so the Auditor may export, K141) | A1, K141 |
| R | Who exported what | `scheduling.export.created` and `automation.runlog.exported`, each with the filters and the row count, never the rows | `SchedulingEvents.ExportCreated`; `AutomationEvents.RunLogExported` |
| E | Rules are carried between tenants by export and import | Tenant import (`Wrenchwell.Tools` `tenant-import`) brings automation rules in DISABLED; an administrator reviews and enables them (K143) | `Wrenchwell.Tools` TenantImport |

## 4. Reminder digests and notices (PMS-22, PLN-10, CO-4, D13, forks K13, K44, K45, K49)

| | Threat | Control as built | Evidence |
|---|---|---|---|
| D | Duplicate or flooded reminders (retries, two workers, catch-up after downtime) | Claim, then send, then record. A `reminder_log` row is claimed first under the unique dedupe key (item, threshold, due date, recipient; `uq_reminder_log_dedupe`). The notice is enqueued through the notifier and outbox in the same transaction, then marked sent. There is one digest per recipient per site-local day, sent from `digest_hour_local` (7). Catch-up sends only the MOST URGENT crossed threshold, never one notice per missed threshold | `ReminderService.cs`; M048 |
| D | A stuck or failing reminder is lost or retried forever | A claim older than `heartbeat_stale_minutes` (180) counts as abandoned and is re-claimed with attempt + 1; the notifier dedupe key keeps the recipient at one notice (K45). A failed row is retried until `reminder_max_attempts` (5), then stays `failed` with code `max_attempts` (K49). The regulated overdue notice repeats every `escalation_repeat_hours` (24), each repeat claimed once | K45, K49; `PmR3GapTests` |
| I | Email addresses in logs | Logs carry the org id, item id, counts and codes only, never a recipient address (CSE-17). `automation_run.error_text` never holds an address. Email is reported as "enqueued", never as "delivered" | K13; [logging-and-pii.md](logging-and-pii.md) |
| I | Notices to the wrong people | Recipients are chosen by permission at the item's site: due digests go to PM team members with `scheduling.view`, regulated overdue and hard-maximum warnings to `scheduling.approve` holders, and clock warnings to `work_orders.view` holders (K44). `pm_overdue_regulated` is an emergency type and cannot be muted. There are no quiet hours in 1a (R-P2) | K44 (RS) |

## 5. RS items in this page

K7 and K137 (system actor bounded by the enable snapshot), K132 and K145 (run-log purge), K136 (edit of an enabled rule),
K138 (deny list), K140 (audit names including `automation.runlog.exported`), K141 (run-log CSV with `automation.view`),
K143 (imported rules disabled), K146 (field roles 404; organization-wide rules need the all-sites grant), K13, K44 and K45
(reminders), K65 (import audit actor).

## Projects (R8, WOM-61 to WOM-63; added at R8 close)

- Isolation: app.project is FORCE RLS with no DELETE grant; work_order.project_id joins only a project of the same organization (fk_work_order_project_id) whose site_ids contain the order's site (tg_work_order_project); out-of-site and other-organization projects answer 404.
- Disclosure: roll-ups and progress are computed at read time over the orders the caller can see; a partial view says "Partial view" and never counts the hidden orders (K154, ruling R-J3); money keys (including the planned budget) are omitted without work_orders.view_costs.
- Integrity: closing a project closes, signs or approves nothing (K149); a work order and its parent cannot sit in different projects (refused in SQL in both directions); Closed and Cancelled are terminal.
- Roles: hold, resume, close and cancel need projects.administer (K155, spec PJ4; Supervisor and Administrator); Technicians see the project name without a link (R-J5).
- Export: projects.export.created is declared in ProjectEvents but no project export route exists in Run 4 (listed gap).

