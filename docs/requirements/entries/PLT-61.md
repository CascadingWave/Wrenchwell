---
id: PLT-61
title: "Rules as configuration: change log, kill switch, idempotency"
module: "Platform (PLT) - Automation rules (E5)"
priority: Should
phase: run4
slice: S3
status: Closed
source: "Business_Requirements/cmms-business-requirements-J-competitive-gap-additions.md J2 PLT-61; W/grounding_B2.md section 3 PLT-61"
parent: "PLT-61 (Module J). Round R7."
decisions: ["Addendum D14", "Addendum D25", "Addendum D24"]
owner-overlap: "PLT-36 change log, tenant export and import, backup and restore, PLT-57 (log), PLT-58 (throttling)"
screens: ["scr-aut-rule-list", "scr-aut-run-log"]
components: []
---

# PLT-61 - Rules as configuration: change log, kill switch, idempotency

## Requirement

Full source text: "Rules are configuration: included in backup and restore and in the tenant export and import; a change log with before and after values (PLT-36); a per-tenant kill switch that stops all rules; execution is idempotent with a retry limit".

Screens: scr-aut-rule-list (kill switch control and per-rule switch, visible state banner when paused), scr-aut-run-log. Permission area: automation.administer for the tenant kill switch; automation.enable for a per-rule switch.

REUSE: tenant configuration store (app.tenant_configuration, SettingsService), audit writer, `INotifier` dedupe key, claim-send-record pattern (CR-7), job host [V grounding_A sections 2, 5; grounding_C]. NET-NEW: rule version rows in the tenant export manifest, the tenant pause flag, the idempotency key (rule version + event id + action index), a retry limit and backoff.

Decision (Addendum D14): the kill switch takes effect immediately; events arriving while paused are dropped, not replayed (stated on the screen) and the log notes the pause once. The switch is audited as `automation.engine.paused` / `automation.engine.resumed` (addendum A2); the per-rule switch audits `automation.rule.disabled` and `automation.rule.enabled`. Rules arrive disabled on tenant import with the change log intact. A restart after action 1 of 2 completes action 2 and does not repeat action 1 (a notice is never double-sent). An event is evaluated with the version enabled at event time. The retry limit is rule data (default 3). RS (roles, audit).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya [SME]: a kill switch you cannot trust is worse than none; test it live [V Module J].
- Edge cases [INF]: kill switch during an in-flight run lets the current action finish and starts no more; resume does not replay dropped events; export of rules never includes secrets.

## Acceptance

### PLT-61-AC1: Kill switch stops everything

- **Given** several Enabled rules and the tenant kill switch turned on by an Administrator
- **When** matching events occur
- **Then** no action runs, the log notes the pause once, the dropped events are not replayed on resume, and the change is audited

### PLT-61-AC2: Restart does not repeat actions

- **Given** a rule with two actions interrupted after action 1
- **When** the worker restarts
- **Then** action 2 completes and action 1 is not repeated (no second notice)

### PLT-61-AC3: Retry limit

- **Given** a retry limit of 3 and an action that keeps failing
- **When** the fourth attempt would run
- **Then** the run is marked Failed and `automation.run.failed` is audited

### PLT-61-AC4: Export, import and change log

- **Given** a tenant export containing rules
- **When** it is imported into a new tenant
- **Then** the rules arrive disabled and the change log with before and after values is intact

### PLT-61-AC5: Permission refusal (negative)

- **Given** a user with automation.enable but not automation.administer
- **When** they use the tenant kill switch
- **Then** the control is disabled with a reason and the API answers 403

### PLT-61-AC6: Tenant isolation

- **Given** organizations A and B
- **When** A turns its kill switch on
- **Then** B's rules keep running, and a B user requesting A's state gets 404

## Out of scope here

Replay of events dropped while paused.

## Open questions

- Dedicated audit event for the kill switch: settled, `automation.engine.paused` / `resumed` (addendum A2).

## Test notes

backend: idempotency key, retry bound, paused state. api: 403/404. integration: export manifest includes rules.

## Resolution (Run 4)

- Evidence: Run 4 round R7 (R7a backend, R7b frontend; the R7 commit) on branch feature/20261104-wrenchwell-run4. Kill switch (automation.administer): paused engine evaluates nothing on the next cycle, one engine_paused note row per pause period, events dropped, audited automation.engine.paused / resumed, administrators notified, banner on the four screens; restart resumes at the first pending action (idempotency per action); retry limit then failed; permission refusal; tenant isolation; tenant import brings rules in disabled with their versions (AC4 verified by a structural test of the import path; a live tenant export/import was not exercised). Tests: AutomationEngineTests (PLT61_*), Run4RoundR7Tests; vitest aut-r7b; E2E run4-r7 (pause/resume).
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).
