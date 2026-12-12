---
id: PLT-58
title: "Automation safeguards, loops, rate limit and dry run"
module: "Platform (PLT) - Automation rules (E5)"
priority: Should
phase: run4
slice: S3
status: Closed
source: "Business_Requirements/cmms-business-requirements-J-competitive-gap-additions.md J2 PLT-58; W/grounding_B2.md section 3 PLT-58 and Q1"
parent: "PLT-58 (Module J). Round R7."
decisions: ["Addendum D14", "Addendum D13", "Addendum D20", "Addendum D26"]
owner-overlap: "PLT-57 (log outcomes), PLT-60 (system actor), PLT-61 (kill switch), D20 deadline clocks, WRQ-09 safety escalation, D13 digest"
screens: ["scr-aut-rule-test", "scr-aut-rule-form"]
components: []
---

# PLT-58 - Automation safeguards, loops, rate limit and dry run

## Requirement

Full source text: "Safeguards: a rule cannot sign, approve, certify or close a regulated record; cannot lower, delay or suppress a safety escalation (WRQ-09), alter a deadline clock, or skip a required field or a status step; loops are prevented (a rule cannot re-trigger itself); a per-tenant rate limit applies; notifications from one event are throttled into one digest; a rule can be tested in dry-run before it is enabled".

Screens: scr-aut-rule-test (dry run over a chosen record or the last N days; lists "would do"), scr-aut-rule-form. Permission area: automation.edit to run a dry run, automation.enable to enable.

REUSE: audit writer, `INotifier` dedupe key and digest pattern (Addendum D13), `ActorKinds`, rule data lookup for caps [V grounding_A section 5]. NET-NEW: a hard deny list in code (status changes, sign, approve, close, regulated fields, clock dates, priority lowering on safety-flagged orders), the `caused_by_run_id` chain with depth, tenant rate counter, the dry-run mode.

Decision (Addendum D14): events emitted by actions carry `caused_by_run_id` and depth; a rule never fires on its own chain; the depth cap (default 2) and the tenant rate cap are rule data. Imports and bulk loads do not trigger rules unless the rule opts in. A rule-created order must satisfy required fields or the action fails. Rules cannot alter deadline clocks or delay safety escalations. Notifications from one event are batched into one digest. Dry run returns "would do" and writes only dry_run rows. Outcomes and audit: `automation.run.loopblocked`, `automation.run.throttled`, `automation.run.skipped` (with reason denied for a deny-list refusal), `automation.run.dryrun`. A regulated record is never changed by a rule: refused, logged, audited (RS: roles, audit).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Brennan [SME]: a rule touching a regulated record or a safety timer is a defect, not a setting [V Module J].
- Rosalie Thibodeaux [SME]: one digest per event, not a flood [V Module J].
- Edge cases [INF]: two rules on one event each see the original event state and run in deterministic order (priority, created, id); an admin alert is sent once when throttling starts.

## Acceptance

### PLT-58-AC1: Loop blocked

- **Given** an Enabled rule "order created, create a follow-up order"
- **When** it creates the follow-up
- **Then** the follow-up does not trigger that rule again, the second evaluation is logged Loop-blocked, and `automation.run.loopblocked` is audited

### PLT-58-AC2: Regulated and safety refusals (negative)

- **Given** a rule "emergency, set priority Low" and a safety-flagged order, and a rule that tries to close or approve a regulated order
- **When** each fires
- **Then** each action is refused and logged Skipped with reason denied, the safety escalation timer continues, and the regulated record is unchanged

### PLT-58-AC3: Dry run writes nothing else

- **Given** a rule over the last 7 days
- **When** a user runs the dry run
- **Then** the page lists 12 would-fire items, only dry_run rows are written, and no order, notice or field changes

### PLT-58-AC4: Rate cap

- **Given** a tenant cap of 20 per minute and 50 events
- **When** they arrive
- **Then** 20 run, 30 are Throttled, one admin alert is sent, and `automation.run.throttled` is audited

### PLT-58-AC5: Imports do not trigger

- **Given** an import of historic orders and a rule without the import opt-in
- **When** the import commits
- **Then** the rule does not fire

### PLT-58-AC6: Tenant isolation

- **Given** organizations A and B
- **When** an A event is evaluated
- **Then** only A counters, rules and records are touched

## Out of scope here

Webhook safeguards (no webhook action in Run 4); AI-suggested rules.

## Open questions

- Depth cap default of 2 and rate cap defaults: rule data, confirm.

## Test notes

backend: chain and depth cases, deny list matrix (structural test no rule path passes a human user id), dry run writes only dry_run. api: 403/404.

## Resolution (Run 4)

- Evidence: Run 4 round R7 (R7a backend, R7b frontend; the R7 commit) on branch feature/20261104-wrenchwell-run4. Safeguards: loops blocked by the caused_by_run_id chain (a rule never fires on its own chain; depth cap from rule data), tenant and rule rate caps per minute (throttled rows, one alert, not replayed), imports do not trigger unless the version opts in, dry run writes only the dry_run row and its audit, regulated records refused except notify (denied_regulated), priority never lowered on a safety order, no status/sign/approve/close/clock/due-date action (catalog, SQL CHECK and engine), tenant isolation. Tests: AutomationEngineTests; vitest aut-r7b (dry run).
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).

## Gate 4 hardening (Run 4)

- Evidence: Gate 4 commits 43bcc15 (Compliance/Security fixes, M057) and 5d72177 (self-close review fixes) on branch feature/20261104-wrenchwell-run4. G4-B3: before every attempt and every non-notify action the subject facts and refusals are re-checked, and set_field priority compares with the current rank. G4-B10 (K158): subject types are mapped in one place and an unknown subject fails closed, so a create_work_order rule on inspection_failed is skipped denied_regulated. Tests: Gate4Stream2Tests G4B3_*/G4B10_*.
- Disposition: resolved, verified by automated tests (red-first plus sibling, full regression at the Gate 4 head); not yet live-verified in an orchestrator walk (Gate 5).
