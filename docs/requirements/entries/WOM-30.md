---
id: WOM-30
title: "Closed work order is locked; corrections are dated addenda; every change logged"
module: "Work orders (WOM)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R6 (R6a red 26ceb49, code 7caca55, E2E fix fd23497; R6b red 26f5bef, code and R6 close commit); full suite 3811/3811 (unit 1432, structural 187, integration incl. Run3 1270), frontend 738/738, E2E 154/154 on a fresh database (run3-r6a, run3-r6b green; MOB-24 3 taps measured by the Playwright harness at 320 x 640, not practitioner-validated), 0 failed requests on 36 Run 3 pages, on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3 s2_rows.md WOM-30; cmms-business-requirements.md line 92; Architecture Addendum v1 D10; docs/podium/domain-rules.md:9; round R6"
parent: "Row WOM-30. Open-question cell: Resolved by WOM-49 (retention)."
decisions: ["D10", "D10a", "Q11", "PR03 3.7, 6.5, 7.5", "CG-09"]
owner-overlap: "WOM-30 owns the seal, addenda and audit rows of the order; WOM-31 owns reopen; WOM-49 owns retention; WOM-64 owns comments on sealed orders"
screens: ["scr-wom-detail", "scr-wom-closeout"]
components: []
---

# WOM-30 - Lock, addenda and audit

## Requirement

Source row text (grounding_B1.md, WOM-30): "A Closed work order is locked. Corrections are dated addenda with a reason. Every status and field change is logged with user, time, old and new value. Closed work orders at a regulated closeout level (and any record type registered under PEN-13 and marked regulated) accept addenda only and cannot be reopened. Each audit row also carries its source (user, rule, import, sync, AI) (PR03 6.5, 7.5)." Priority Must, phase 1a, evidence CMP 2/4 (audit trail); SME:WF, AR; PR03 3.7, 6.5. Binding domain rule: 'A closed work order is locked. Corrections are dated addenda with a reason (WOM-30)' (docs/podium/domain-rules.md:9; stack-rules.md:48).

Reuse status: REUSE the freeze trigger pattern (`app.tg_custody_returned_freeze` at the end of `Wrenchwell.Data/Migrations/Sql/M028_Custody.sql`, copied from `tg_transfer_completed_freeze`, M008) to reject updates to a Closed `work_order` and its closeout rows; `platform.tg_reject_delete` and `DeleteGuardMiddleware` (`Api/Infrastructure/DeleteGuard.cs:17`); `IAuditWriter` and the hash chain (`Modules.Audit/AuditWriter.cs`, `ActorContext` source such as job); row-version concurrency. NET-NEW: `work_order_addendum` (order, dated, reason, field, old value, new value, author) with its own isolation class. The audit source values user, rule, import, sync and AI map to the existing actor kinds (ActorKind.SystemJob and the Source string); sync and AI sources exist only as values.

Screens: addendum form and the addendum list on scr-wom-detail; the 'Locked' banner and offered addendum action on scr-wom-closeout. Permission area: work_orders (edit for addendum; administer not needed). Audit events: workorders.addendum.added, workorders.workorder.closed; every field change before close is audited with old and new value.

Decision (RS, audit and retention): at a regulated closeout level (flag on the closeout level, PEN-13 `regulated` flag) the seal accepts addenda only and reopen is not offered. Decision: the printed or displayed order shows addenda marked as addenda. Decision: a technician who mistyped a time uses 'Ask for a fix' (a correction request that a permitted office user files as an addendum); the technician sees both values.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: addenda must show who changed what; audit rows follow the longest retention of the record (CG-11) [V grounding_B1 WOM-30].
- Rosalie Thibodeaux [SME]: a mistyped time needs a request-for-fix path, not a support ticket [V grounding_B1].
- Marcus Delacroix [INF]: the Closed state is enforced in the database (trigger), not only in the screen.
- Anil Raman [INF]: an addendum never changes occurred-at timestamps used for KPIs; it adds a corrected value with its own occurred-at.

## Acceptance

### WOM-30-AC1: Edit refused, addendum offered

- **Given** a Closed order and a user with work_orders.edit
- **When** they try to change a field on scr-wom-detail
- **Then** the edit is refused with the reason, an addendum form (field, new value, reason) is offered, and saving it stores a dated addendum with old and new value and writes workorders.addendum.added

### WOM-30-AC2: Database enforces the seal (negative)

- **Given** a Closed order
- **When** a direct update of the order row, a delete, and an insert of a closeout row are attempted as the application role
- **Then** each is rejected by the freeze or reject-delete trigger, the order is unchanged, and an update by organization B's context finds nothing (404 on the API)

### WOM-30-AC3: History shows source (SME edge)

- **Given** field changes made by a user, by a rule and by an import
- **When** a viewer opens the history
- **Then** each row shows user, time, old and new value and the source, and the addendum is marked as an addendum and not as an edit

### WOM-30-AC4: Regulated level takes addenda only

- **Given** a Closed order at a regulated closeout level
- **When** reopen is attempted
- **Then** reopen is refused (the action is absent in the UI and 409 on the API), and an addendum is still permitted

### WOM-30-AC5: Phone, 320 px (ask for a fix)

- **Given** a technician on a 320 px screen with a mistyped time on a Closed order
- **When** they tap 'Ask for a fix' and send on a failing link
- **Then** 'Not sent' with Retry shows, the typed request is kept, one request exists after the retry, and the technician sees the original and the requested value side by side

## Out of scope here

Reopen window (WOM-31), retention configuration (WOM-49), comments on sealed orders (WOM-64), PDF print (WOM-38).

## Open questions

- Which fields may be corrected by addendum versus never (lean: all fields except lifecycle timestamps and signatures, which only get an explanatory addendum).

## Test notes

backend: trigger, addendum rules, audit source. api: 403/404/409. isolation: `work_order_addendum` class with negative control and freeze test (custody pattern). e2e (@phone): ask for a fix.

## Run 9 wording amendment (AM-21)

Amended text (AM-21, Run 9; docs/requirements/run9-amendment-log.md): "**Closed work orders at a regulated closeout level (and any record type registered under PEN-13 and marked regulated) accept addenda only and cannot be reopened.**"

Amended by AM-21 (Run 9); mechanism built by PEN-13.
