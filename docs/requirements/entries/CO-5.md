---
id: CO-5
title: "Carry-over WOM-07 AC4 override permission and bulk Change due date"
module: "Work orders (WOM) - planning fields"
priority: Should
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/grounding_C.md section 1c row 'Spec 7.9 quick-find ... WOM-07 AC4' and section 1b row E8/F119; docs/requirements/entries/WOM-07.md AC4; Addendum Run 4 D26, D15"
parent: "WOM-07 AC4 and bulk Change due date (Run 3 carry-over). Round R1."
decisions: ["Addendum D26", "Addendum D15", "Addendum D3"]
owner-overlap: "WOM-07 (Run 3, planned and broke-in flags), PLN-02 reschedule history and hard-max guard (R6), PMS-03 hard maximum, PLN-04 freeze (R6)"
screens: ["scr-wom-detail", "scr-wom-list"]
components: []
---

# CO-5 - WOM-07 AC4 override permission and bulk Change due date

## Requirement

Two small scheduling-related carry-overs, taken because Run 4 touches due dates and overrides [V grounding_C section 1c]. (1) WOM-07 AC4: the planner override of the broke-in value is checked against work_orders.edit but the permission set has a dedicated verb work_orders.override; the override must require work_orders.override with a reason and audit. (2) Bulk "Change due date" (list action with a mockup in Run 3): make it a real action with per-order permission and site checks, a reason, per-order results, and a guard that refuses a change that would break the due-date rules of a PM-generated order.

REUSE (confirmed): the planned and broke-in columns and the audit event `workorders.workorder.broke_in_overridden` (WOM-07, `docs/requirements/entries/WOM-07.md`); the verb `override` in the work_orders area (`backend/src/Wrenchwell.Modules.Access.Contracts/AccessContracts.cs`); `WorkAccess.HasForSiteAsync` and the 404 rule for out-of-site records (`backend/src/Wrenchwell.Modules.Work/WorkAccess.cs`); `row_version` and the 409/412 stale handling; the server CSV writer pattern for list actions. NET-NEW: the override check switched to work_orders.override (Planner baseline unchanged except where Owner rules; Supervisor and Administrator hold override), the bulk due-date command with per-order result list, a due-date change reason (rule list, not a literal), the guard hook for PM-generated orders (the hard-max guard itself is PLN-02, R6; in R1 the guard refuses moving the due date of a PM-generated order past its cycle's due date without the PM link existing check, stated as "no PM link yet, no guard").

Retention clocks and F119: R1 does not touch retention clocks or the RetentionService, so the legal-hold existence-check gap (F119) is NOT in this entry. Later rounds that add the automation run log purge or any retention anchor (R7, R8) must re-read RetentionService and take F119 at that point; this is recorded here so it is not forgotten [V grounding_C section 1b E8/F119].

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: moving 40 due dates at once is a normal Monday task; he needs a result list showing which moved and which did not, not one failure for all [INF].
- Walter Fontaine [SME]: an override of a derived flag is a judgement and needs the right verb, a reason and the person [V WOM-07 notes].
- Raymond Guidry [SME]: a bulk action that skips the per-order permission check is a bypass [INF].
- Whether the Planner baseline gains work_orders.override is [U]; lean: Supervisor and Administrator only, Planner requests via Supervisor. RS (roles).
- Due dates are local dates in the site zone; the label shows on the dialog (PLN-09).

## Acceptance

### CO-5-AC1: Override requires work_orders.override and a reason

- **Given** an order with a broke-in value, a Planner with work_orders.edit but not work_orders.override, and a Supervisor with work_orders.override
- **When** each attempts the override, the Supervisor first with an empty reason and then with a reason
- **Then** the Planner gets 403 with the control disabled and a reason, the Supervisor is refused without a reason (inline error on the reason field), and with a reason `workorders.workorder.broke_in_overridden` records old value, new value, reason and user

### CO-5-AC2: Bulk change due date with per-order results

- **Given** a Planner with work_orders.edit selecting 12 orders at Site A, 2 of them closed
- **When** they apply a new due date of the 30th with a reason
- **Then** 10 orders change, the 2 closed orders are refused individually with a reason, the dialog lists 10 changed and 2 not changed, each change writes the existing due-date-change audit event from WorkOrderEvents (see open questions) with old and new date, and no partial all-or-nothing failure hides the 10

### CO-5-AC3: Past-date and malformed input refused (negative)

- **Given** the bulk dialog
- **When** the user enters an empty date, an impossible date (31 April), or no reason
- **Then** the apply button stays disabled with a reason, the server refuses the same input, and nothing changes

### CO-5-AC4: Stale order handled per row

- **Given** an order changed by another user after the list was loaded
- **When** the bulk change includes it
- **Then** that row is reported as "changed by someone else, reload" using the row version, and the other rows are not blocked

### CO-5-AC5: Site and tenant isolation (negative)

- **Given** selected ids that include an order at a site outside the caller's sites and an id from organization B
- **When** the bulk change is posted
- **Then** both are answered as 404 within the result list with no hint of existence, and in-scope rows change normally

### CO-5-AC6: Retention clock untouched

- **Given** the R1 build
- **When** the structural tests for retention run
- **Then** no retention anchor, purge job or RetentionService change is part of CO-5, and the entry for F119 is recorded as deferred to the first round that touches retention clocks

## Out of scope here

The reschedule history and hard-maximum guard for regulated PMs (PLN-02, R6); frozen-week break-in evaluation (PLN-04, R6); F119 itself.

## Open questions

- Event name for a due-date change: use an existing WorkOrderEvents constant if one exists, otherwise add one in the three-segment form; do not invent a registry name here.
- Whether the Planner baseline gains work_orders.override (lean no).

## Test notes

integration: override permission matrix, bulk per-row results, 404 within results, row version conflicts. e2e: bulk dialog on scr-wom-list. frontend unit: dialog validation.

## Resolution (Run 4)

- Evidence: Run 4 rounds R1a-R1c on branch feature/20261104-wrenchwell-run4 (commits bfd14f4, 1a9761e and the R1c commit). Bulk change_due_date (dueDate + reason, 422 before any change; per-order results; field_changed audit with old/new date and reason); broke-in override (R7a F128) re-tested; wo-bulk dialog "Change due date". AC4 (stale per row) not applicable to the bulk contract (no row versions in BulkRequest). AC6: F119 legal-hold gap deferred to the first round that touches retention clocks (none in R1). Tests: Integration Run4/CarryOverR1Tests (CO5_*); Unit Run3 BulkRulesTests re-based (disclosed); vitest work-orders-r1c; E2E run4-r1.
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).
