---
id: PLT-57
title: "Automation run log"
module: "Platform (PLT) - Automation rules (E5)"
priority: Should
phase: run4
slice: S3
status: Closed
source: "Business_Requirements/cmms-business-requirements-J-competitive-gap-additions.md J2 PLT-57; W/grounding_B2.md section 3 PLT-57"
parent: "PLT-57 (Module J). Round R7."
decisions: ["Addendum D14", "Addendum D25", "Addendum D24"]
owner-overlap: "PLT-58 (outcomes loop-blocked, throttled), PLT-61 (idempotency), retention registry"
screens: ["scr-aut-run-log"]
components: []
---

# PLT-57 - Automation run log

## Requirement

Full source text: "Every rule firing writes to a run log (rule, trigger, record, outcome, time) that an administrator can search; run-log retention is configurable".

Screen: scr-aut-run-log (filters by rule, outcome, record, date; row count; paging). Permission area: automation.view (administrators; Auditor read via view).

REUSE: audit writer, retention registry (`rules.record_type` rows in system-seed.json), rule data for retention days, table pattern with filters and row count [V grounding_A section 5]. NET-NEW: `automation_run` and `automation_run_action_log` (rule version, trigger event id, subject record type and id, outcome, action results, bounded error text, idempotency key, `caused_by_run_id`, depth), the purge-supported record type.

Decision (Addendum D14, D25): every run is logged in all outcomes, including executed, skipped (also used for refused by a safeguard, with the reason code), throttled, loop-blocked, failed and dry-run. Each writes `automation.run.*` audit events with actor kind rule: `automation.run.executed`, `automation.run.skipped`, `automation.run.throttled`, `automation.run.loopblocked`, `automation.run.failed`, `automation.run.dryrun`. Records are referenced by id, not free text. The log is purge-supported after 400 days (rule data), the purge job audits itself, audit rows are kept (RS: retention). No user delete action.

State table, automation run (Queued > Executed | Failed | Skipped | Throttled | Loop-blocked | Dry-run):

| From | To | Event | Roles | Guard | Timer |
|---|---|---|---|---|---|
| Queued | Executed | all actions succeed | system (rule) | version enabled at event time | none |
| Queued | Failed | an action fails after the retry limit | system | retries exhausted | backoff |
| Queued | Skipped | conditions false, scope excluded, safeguard denied or engine paused | system | reason code recorded | none |
| Queued | Throttled | tenant rate cap reached | system | cap from rule data | none |
| Queued | Loop-blocked | rule already in the causing chain or depth cap hit | system | chain check | none |
| Queued | Dry-run | run from scr-aut-rule-test | automation.edit | writes only the log row | none |

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya [SME]: if it is not in the log it did not happen [V Module J].
- Edge cases [INF]: inactive recipient shows failed with reason and retry count; indexes for volume (tens of rules per tenant); retention shortened never deletes audit rows; filters preserved on reload.

## Acceptance

### PLT-57-AC1: Run row content

- **Given** a rule that fires on order 123
- **When** an Administrator opens the log
- **Then** the row shows rule, version, trigger event, order 123, outcome Executed and time in the site zone, and `automation.run.executed` was audited with actor kind rule

### PLT-57-AC2: Failure is recorded with a reason

- **Given** a notify action whose recipient is inactive
- **When** the run completes
- **Then** the outcome is Failed with a bounded reason and retry count, and `automation.run.failed` is audited

### PLT-57-AC3: Retention purge

- **Given** run rows older than the retention days
- **When** the purge job runs
- **Then** only run-log rows are removed, audit rows remain, and the purge audits itself

### PLT-57-AC4: Permission and no delete (negative)

- **Given** a Technician and an Administrator
- **When** the Technician opens the log URL, and the Administrator looks for a delete action
- **Then** the Technician gets 403, and no delete action or endpoint exists

### PLT-57-AC5: Tenant isolation and site scope

- **Given** organizations A and B, and a rule scoped to Site A
- **When** a B user requests an A run id, or a Site B-only user lists runs
- **Then** the B user gets 404 and the Site B user sees no Site A run

## Out of scope here

Run log analytics; export of the log beyond the standard export convention.

## Open questions

- None.

## Test notes

backend: every outcome writes a row and audit event. api: 403/404. isolation test class with negative control for both tables.

## Resolution (Run 4)

- Evidence: Run 4 round R7 (R7a backend, R7b frontend; the R7 commit) on branch feature/20261104-wrenchwell-run4. Run log: one automation_run row per match (rule, version, event, subject, outcome executed/skipped/throttled/loop_blocked/failed/dry_run, reason code, chain, actions), failures with a reason, purge after runlog_retention_days through the retention engine only (audit rows kept; runs that created an order are kept), no delete route, CSV export (automation.view, neutralised, audited automation.runlog.exported), site scope and isolation. Screen scr-aut-run-log. Tests: AutomationRunLogTests; vitest aut-r7b; E2E run4-r7.
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).
