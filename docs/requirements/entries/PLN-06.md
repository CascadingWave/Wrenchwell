---
id: PLN-06
title: "Readiness check (Run 5: parts availability replaces 'parts not checked')"
module: "Planning (PLN)"
priority: Should
phase: run5
slice: S4
status: Closed
resolved: 2026-11-07
reopened: "Run 5, round R2 (parts component evaluated from INV-16 availability). The Run 4 resolution below is kept as history."
source: "Runs/Run4/work/s3_rows.md row PLN-06; W/grounding_B2.md section 1 PLN-06; Module B PLN-06. Run 5: Architecture Addendum Run 5 D10, D18; Runs/Run5/work/grounding_A.md section 1.1 (PlanningReadiness.cs:178-179)"
parent: "PLN-06 (Module B). Round R6 (Run 4); R2 (Run 5)."
decisions: ["Addendum D17", "Addendum D12", "Addendum D24", "Run 5 Addendum D10", "Run 5 Addendum D18"]
owner-overlap: "PLN-05 (backlog uses this definition), PLN-01 and the Schedule-to dialog (shows readiness), WOM-11 (qualification warning), INV-16 (supplies availability only), INV-15 (reservations)"
screens: ["scr-pln-readiness", "scr-pln-schedule-dialog", "scr-pln-backlog", "scr-stk-availability"]
components: ["readiness-panel", "readiness-chip"]
---

# PLN-06 - Readiness check

## Requirement

Full source text: "Readiness check (owner of 'ready'): parts available (from INV-16), permit status, qualification warning, access or shutdown window. Shows a ready flag. PLN-05, INV-16 and the AI items refer to this definition and do not restate it".

Screens: scr-pln-readiness (a panel on the work order and a chip on the board and backlog; one mockup), shown also inside scr-pln-schedule-dialog. Permission area: scheduling (scheduling.view with the order).

Run 4 (history, kept): REUSE permits and permit templates (app.permit_template, work order permits), qualifications with expiry (app.qualification, WorkOrderAssignments.CheckAssignmentAsync warnings), checklist attached state, asset status, site calendar for the shutdown window [V grounding_A sections 2, 4]. NET-NEW then: the readiness evaluation (per component ok, not ok, unknown, not applicable plus overall flag with reasons) evaluated for the scheduled date, and the parts availability port returning unknown (Addendum D17).

Run 4 decision (kept): at schedule time the check covers asset available, qualification present, permit and safety items present, checklist attached; parts shows "not checked" until Run 5 and an order is never Ready by default when parts is unknown. A qualification warning does not block assignment (WOM-11). A missing permit blocks start, not close. Evaluation uses the scheduled date, not only today. No planner force-ready override of a not_ok permit; readiness is computed and not stored as an audited fact, so no audit event is defined here.

Run 5 (this re-opening): REUSE the evaluator `BE/Wrenchwell.Modules.Scheduling/PlanningReadiness.cs` where the parts component is hard-coded `new(RV.Parts, RV.Unknown, RV.PartsNotChecked)` at lines 178-179 ("answers unknown until Run 5"), the readiness consumers (backlog, board cards, schedule preview, work order panel) and the existing force-ready behaviour [V grounding_A section 1.1; Run 4 resolution]. NET-NEW: a call to `IPartsAvailability` (Inventory.Contracts; Scheduling references contracts only, ModuleReferenceTests holds) replaces the hard-coded unknown. Component rules (the definition PLN-06 owns; INV-16 supplies facts only):
- Not applicable: the order has no part lines.
- Ok (ready): every catalogue line is Reserved or Available now at the order's site.
- Not ok (short): any catalogue line is Partial or Missing, with a reason naming the part and shortfall, and "on order, due <date>" when INV-16 returns a date (on order is never counted as available; conservative, orchestrator default).
- Unknown: any line is a text or non-catalogue line (not checked), or availability cannot be answered. Never Ready while unknown (unchanged rule).
The result is computed at read, so a stock change shows on the next read and a reschedule recomputes. The force-ready override (scheduling.edit, with a reason, existing in Run 4) is unchanged: it never overrides a not_ok permit; it may be used for short or unknown parts and the reason is kept as the existing move or order event payload (no new audit name).

Audit events: none new (computed, not stored).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

Run 4 (kept):
- Gwendolyn Hebert [SME]: never show a green flag when parts were not checked [V grounding_B2].
- Walter Brennan [SME]: a required permit can never be waived by a planner [V grounding_B2, Run 3 ruling on permits].
- Edge cases [INF]: permit expiring before the scheduled date; asset out of service; reschedule recomputes; the check reads only what the caller may see (site scope).
- Source of "permit cleared" in this build is [U]; lean: work order permit status.

Run 5 additions:
- Gwendolyn Hebert [SME]: green only when the parts are in the building and held for this job; "on order" is not ready, but it should show the date [INF].
- Marcus Delacroix [SME]: partial availability must name the line that is short so the planner knows what to chase [V grounding_B INV-16 failure modes].
- Rosalie Thibodeaux [SME]: a technician-side chip should read the same as the planner's; one server evaluator, no client re-derivation [V Run 4 resolution: one server evaluator].
- On-order-before-the-scheduled-date counting as ready is [U]; lean no.

## Acceptance

### PLN-06-AC1: All components ok [Run 4, kept]

- **Given** an order whose asset, qualification, permit and checklist checks pass and parts is not applicable
- **When** the panel renders
- **Then** it shows "Ready" with each component listed

### PLN-06-AC2: Parts not checked is not ready (negative) [Run 4, kept; amended in Run 5]

- **Given** an order with parts lines and no stock module
- **When** the panel renders
- **Then** it shows "Parts not checked" and the overall flag is not Ready

Run 5 note: "no stock module" no longer exists; the same outcome now applies to text or non-catalogue lines (R5-AC3).

### PLN-06-AC3: Permit expiring before the date [Run 4, kept]

- **Given** a permit that expires the day before the scheduled date
- **When** the order is scheduled to that date
- **Then** the order is not ready with the reason "permit expires", and the Schedule-to dialog shows it

### PLN-06-AC4: Qualification warning does not block [Run 4, kept]

- **Given** a required qualification the assignee lacks
- **When** the order is assigned and scheduled
- **Then** the save succeeds, the warning is listed in the panel, and readiness shows it as a warning

### PLN-06-AC5: Site scope and isolation [Run 4, kept]

- **Given** a user limited to Site A and a user of another organization
- **When** each requests the readiness of a Site B order or an order of the other organization
- **Then** the answer is 404

## Run 5 acceptance

### PLN-06-R5-AC1: Parts ready from availability

- **Given** an order whose catalogue lines are all Reserved or Available now at its site and whose other components pass
- **When** the panel, board chip and backlog render
- **Then** parts shows ok, the overall flag is Ready, and the evidence lists each line with its status (from INV-16)

### PLN-06-R5-AC2: Short parts are not ready, with the reason

- **Given** a line for 5 with 2 available, and another line Missing with a PO due 2026-12-01
- **When** readiness is read
- **Then** parts is not ok, the overall flag is not Ready, the reasons read "Part X short by 3" and "Part Y on order, due 2026-12-01" (on order is not counted as available), and the Schedule-to dialog shows the same

### PLN-06-R5-AC3: Never Ready while unknown (negative)

- **Given** an order with one text or non-catalogue line and every catalogue line available
- **When** readiness is read
- **Then** parts is unknown with "Parts not checked", and the overall flag is not Ready; the same holds if availability cannot be answered

### PLN-06-R5-AC4: No parts lines

- **Given** an order with no part lines
- **When** readiness is read
- **Then** parts is not applicable and does not hold the order back

### PLN-06-R5-AC5: Recompute after a stock change or a reschedule

- **Given** an order showing parts short
- **When** a receive makes the stock available (or a reservation of another order is released) and the page reads again, and separately the order is moved to another date
- **Then** parts shows ok on the next read, with no stale chip, and the reschedule recomputes all components

### PLN-06-R5-AC6: Force ready keeps its limits

- **Given** an order not ready because parts are short, and another not ready because a permit is not ok
- **When** a user with scheduling.edit uses Force ready with a reason on each
- **Then** the first may be forced (the reason is kept in the existing event payload); the second is still refused (a not_ok permit is never overridden); no new audit name is introduced

### PLN-06-R5-AC7: Scope, stock detail and isolation (negative)

- **Given** a Site A-only user, a user without inventory.view, and a user of organization B
- **When** each requests readiness of a Site B order, readiness of a Site A order, and an A order id
- **Then** the Site B order and the A order id answer 404; the user without inventory.view sees the status and shortfall words but no bin or cost detail

## Out of scope here

Defining availability (INV-16); reserving (INV-15); a time-phased projection of stock at the scheduled date; the AI items that refer to this definition.

## Open questions

- Source of permit cleared: lean work order permit status (Run 4).
- On-order due before the scheduled date as ready: lean no.

## Test notes

Run 4 backend: component matrix and date-aware permit check. api: 404. e2e: panel states.

Run 5: unit: component matrix extended with parts ok, short, unknown, not applicable. structural: the evaluator no longer returns a hard-coded unknown for parts; Scheduling references Inventory.Contracts only; the Run 4 test asserting "Parts not checked" for catalogue lines is amended on purpose. integration: recompute on receive, no N+1 for board chips, 404. E2E: panel and chip states on desktop.

## Resolution (Run 4)

- Evidence: Run 4 round R6b (backend, frontend; the R6b commit) on branch feature/20261104-wrenchwell-run4. Readiness: one server evaluator (asset available, qualification warning only, permits and safety items valid for the scheduled date with 'permit expires <date>', checklist attached, access window, parts always 'Parts not checked' until Run 5) used by the backlog, board cards, the schedule preview and the readiness panel on work order detail; force ready with a reason (scheduling.edit) never overrides a not_ok permit and is cleared when a scheduled order moves; transitions recorded in the move/order event payload (no new audit name). Tests: BacklogReadinessTests (PLN06_*); vitest pln-r6b; E2E run4-r6b.
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).
- Re-opened for Run 5 round R2; the Developer adds a Run 5 resolution at the end.
