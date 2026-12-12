---
id: WOM-31
title: "Reopen a Closed work order within a window, with a reason"
module: "Work orders (WOM)"
priority: Should
phase: run3
slice: S2
status: Closed
resolution: "R6 (R6a red 26ceb49, code 7caca55, E2E fix fd23497; R6b red 26f5bef, code and R6 close commit); full suite 3811/3811 (unit 1432, structural 187, integration incl. Run3 1270), frontend 738/738, E2E 154/154 on a fresh database (run3-r6a, run3-r6b green; MOB-24 3 taps measured by the Playwright harness at 320 x 640, not practitioner-validated), 0 failed requests on 36 Run 3 pages, on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3 s2_rows.md WOM-31; cmms-business-requirements.md line 93; Architecture Addendum v1 D10; round R6"
parent: "WOM-30 (lock and addenda). Row WOM-31."
decisions: ["PD20", "Q11", "PR03 3.7", "D10"]
owner-overlap: "WOM-31 owns reopen; WOM-30 owns the seal and the regulated exception; WOM-25 owns signatures (superseded marking); reporting owns the reopen count"
screens: ["scr-wom-detail"]
components: []
---

# WOM-31 - Reopen

## Requirement

Source row text (grounding_B1.md, WOM-31): "A Closed work order that is not at a regulated closeout level can be reopened within an admin-set window with a reason, and reopening is reportable. Reopening returns it to In progress (accepted by the Orchestrator 2026-10-31, PR03), keeps the first and the latest completed and closed timestamps, preserves earlier signatures in the history (marked as superseded, never erased), and KPIs continue to use the first completion while reporting the reopen count. Regulated closeout levels cannot be reopened: they take addenda only (WOM-30)." Priority Should, phase 1a-S, evidence SME:MD; PR03 3.7; decisions PD20, Q11 MD.

State table row: Closed -> In progress, who: a user with work_orders.reopen, guards: order not at a regulated closeout level, inside the admin-set window, reason given; audit event workorders.workorder.reopened.

Reuse status: NET-NEW transition on the work order service; the freeze trigger (`M028_Custody.sql` pattern) must allow exactly this transition (a controlled unseal) and nothing else. NET-NEW columns: first_completed_at, latest_completed_at, first_closed_at, latest_closed_at, reopen_count; signature rows get a superseded marker (never deleted; `tg_reject_delete`). REUSE `IAuditWriter` and the admin settings through rule data (`RuleLookup`, `Data/RuleLookup.cs`; a numeric window is rule-governed, `RuleGovernedLiteralTests.cs` bans literals). Screens: reopen action and reason dialog on scr-wom-detail. Permission area: work_orders (reopen).

Decision (RS, audit and roles): reopen requires its own permission (work_orders.reopen), a reason, and is audited with the superseded signatures listed. Decision: the reopen window default is 7 days, admin-set; after it only addenda are allowed. Decision: reopen never undoes cost already posted (INV-14); new time and cost add to the order.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: first and latest completed timestamps must both be kept so cycle time is not reset [V grounding_B1 WOM-31].
- Walter Fontaine [SME]: a reopen cannot undo cost already posted on a closed order (INV-14) [V grounding_B1].
- Walter Fontaine [INF]: earlier signatures stay visible, marked superseded, so an auditor sees the full history.
- Anil Raman [INF]: KPIs use the first completion and the reopen count is reportable.
- The default 7-day window is [U]; it is an admin setting.

## Acceptance

### WOM-31-AC1: Reopen within the window

- **Given** a Closed non-regulated order inside the admin window and a user with work_orders.reopen
- **When** they reopen it with a reason
- **Then** the status returns to In progress, the first and latest completed and closed timestamps are both kept, reopen_count increases, and workorders.workorder.reopened is audited with the reason

### WOM-31-AC2: Signatures superseded, not erased

- **Given** a reopened order that had a completer and a verifier signature
- **When** the signatures are viewed
- **Then** both show as 'superseded' with their original signer, time and meaning, and no signature row was deleted

### WOM-31-AC3: Refused cases (negative)

- **Given** a regulated Closed order, an order outside the window, a user without work_orders.reopen, and a user of organization B
- **When** each reopen is attempted
- **Then** the first two are refused (409 with a reason; the action is absent on the screen), the third gets 403, organization B gets 404, and nothing changes

### WOM-31-AC4: Cost and KPIs (SME edge)

- **Given** an order closed with 80.00 USD labor that is reopened and then worked another hour
- **When** cost and KPIs are read
- **Then** the earlier posted cost is unchanged, the new hour adds to the order, KPIs use the first completion, and the reopen count shows 1

### WOM-31-AC5: Phone, 320 px

- **Given** a supervisor on a 320 px screen
- **When** they open the reopen dialog and submit on a failing link
- **Then** the dialog shows 'Not saved' with Retry, the reason text is kept, the status is not shown as reopened, and one reopen exists after the retry

## Out of scope here

Regulated orders (addenda only, WOM-30), reopen reports (Module G), changing the window per type.

## Open questions

- Window default and whether it differs per type (lean: single admin value).

## Test notes

backend: guard matrix, controlled unseal in trigger, timestamps. api: 403/404/409. isolation: shares closeout/signature classes. e2e (@phone): reopen dialog.
