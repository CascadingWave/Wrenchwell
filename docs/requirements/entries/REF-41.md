---
id: REF-41
title: "Exceedance record and work orders from pack templates, unassigned"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R4"
status: Resolved
source: "F5 file row REF-41 (F5-REF-41-1..5); grounding G3 (REF-41, finding 7)"
tag: PARTIAL
decisions: ["RR11", "RR12", "RR15", "Run 12 S33 handler pattern", "D5", "A9"]
owner-overlap: "WOM-03 (work order creation), WOM-30 (regulated record seal), A9 (closeout), REF-38 (once only), REF-42 to 44 (leaks and tests on the record), REF-29 (R3 clock templates), REF-66 (R6 packet)"
screens: ["refrigerant/exceedances", "refrigerant/exceedances/:id (summary, work orders)", "Work order planner queue (existing)"]
components: ["pack record type refrigerant_exceedance (layout v1)", "manifest keys work_order_types and work_order_templates", "WorkOrderTypesPackHandler and WorkOrderTemplatesPackHandler", "IPackWorkOrders.CreateFromTemplateAsync", "POST /refrigerant/exceedances/{id}/work-orders", "M256"]
---

# REF-41 - Exceedance record and work orders

## Requirement

**Exceedance record and work orders.** An "exceeds" result creates one **exceedance record** (appliance, calculation, rate, threshold, exceedance date, rule set, chain) and a **leak repair work order** from a pack template, **unassigned in the planner queue** (D5), due on the repair clock. The pack ships work order templates: leak inspection (regulated inspection closeout level), initial verification test and follow-up verification test (regulated inspection level), leak repair (breakdown level with pack fields). The roles named in settings are notified. Acceptance (F5): an exceeding addition produces one exceedance record and one unassigned work order with the due date; nobody is auto-assigned; closing a regulated-level work order follows A9.

Priority: Must (Pack-1). Source (F5): S84 84.106(c), (d); D5; WOM-03; A9. Open question: none.

## Grounding

Tag: PARTIAL. Source: G3 REF-41 and finding 7.

- Pack record types are data (`record_types` handler `Retention/PackContentHandlers.cs:20`, `M089:18-30`, versioned layouts `M114`, occurrence block `M215`, entries and links `M113`, addenda, signing and lock, retention anchors). A regulated type needs a closing status (`ck_record_type_regulated_closing`). CG11 is built (F5-REF-41-1 stale).
- Work order type settings come only from the config baseline and `WorkOrderSettingsService.AddTypeAsync` (`Config/ConfigBaseline.cs:112-130`); the manifest has no key for types or templates (`Hosting/PackContentRegistration.cs:24-47`); a type value without a setting fails create (`Work/WorkOrderCreation.cs:75-76`). Core `app.work_order_template` exists (`WorkOrderTemplateService`); `IWorkOrderRulePort.CreateFromTemplateAsync` creates from a template with a caller-supplied id, replay returns the existing order (`Work/WorkOrderRulePort.cs:36-75`) but is shaped for rules.
- `ICorrectiveWorkOrders` hard-codes the Corrective type and source follow_up (F5-REF-41-4): a new Work.Contracts port is needed. Closeout level is the type setting snapshot; `regulated_inspection` SEALS the order at close (`Work/CloseoutService.cs:806-807`, addenda only, `WorkOrderAddenda.cs`). Creation never assigns (D5).
- RR15: manifest keys `work_order_types` (carrying closeout level) and `work_order_templates`, a Work port creating from a pack template, unassigned.

## Design

- Manifest keys (Run 12 S33 handler pattern, validated at load with file and path, provisioned at switch-on and on content adopt, audited, never overwriting an existing code): `work_order_types` item `{code, label, closeout_level, verification_required, planned_default, regulated, required_qualification_codes, citation?}` -> `ref_inspection` (`regulated_inspection`), `ref_repair` (`breakdown`); `work_order_templates` item `{code, type_code, title, description, checklist_template_code, planned_work, estimated_hours, custom_field_codes}` -> `ref_leak_inspection`, `ref_initial_test`, `ref_followup_test`, `ref_leak_repair`. M256 adds `pack_code` and `pack_item_code` so provisioning is idempotent. A changed definition in a later content version creates a new template version through the template service.
- `IPackWorkOrders.CreateFromTemplateAsync(templateCode, assetId, dueOn, id, actor)`: person check, `work_orders.create` at the asset's site, unassigned (no assignee, no crew), the id is caller-supplied so a replay returns the existing order.
- Exceedance record: layout of the spec section 2.2, regulated, person-only, addenda only, status `open` to `closed`; links `asset`, `repair` (work order). `ref_leak_repair` carries the pack custom fields `ref_failed_component` and `ref_failure_code`, enforced at closeout.
- Repair work order: created in the exceedance transaction with the pre-allocated id and the repair clock's due (the clock exists first in the same transaction).
- Other templates: `POST /refrigerant/exceedances/{id}/work-orders` `{templateCode, id?, leakEntryId?}` creates `ref_leak_inspection`, `ref_initial_test` or `ref_followup_test`, unassigned, linked with role `leak_inspection` or `verification`, due on the matching clock (or the repair clock when no follow-up clock exists yet).
- Roles notified: type `ref_exceedance_created`, audience from `refrigerant.notify_roles.ref_exceedance_created`.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Planner lens (Tom Becker persona): the work order shows up unassigned in my queue with the legal date on it; I assign it, the app never does [INF, D5].
- Compliance lead lens: a regulated-level close must seal the order so the test result cannot be rewritten later, only addended [INF, A9].
- Technician lens: checklists are starters; the real procedure is the company's, not shipped text [INF].

## Acceptance

### REF-41-AC1: one record, one unassigned work order with the due date (source acceptance)
- **Given** organization Alpha with the pack on, RK-1A (full charge 100 lb) and Marcus Reyes posting an exceeding addition on 2027-03-01
- **When** the posting commits
- **Then** one `refrigerant_exceedance` record exists with appliance, calculation run, rate, threshold, exceedance date 2027-03-01, rule set and chain, one work order of type `ref_repair` from template `ref_leak_repair` exists in the planner queue with no assignee and due 2027-03-31, the record links it with role `repair`, the roles of `ref_exceedance_created` are notified, and nobody was auto-assigned

### REF-41-AC2: leak work order opened later keeps the clock date
- **Given** the chain of AC1 and Tom Becker (`work_orders.create` at Harbor Cold Store, `refrigerant.create`)
- **When** on 2027-03-09 Tom creates a work order from `ref_leak_inspection` for RK-1A through the exceedance
- **Then** the order is of type `ref_inspection` (closeout level `regulated_inspection`), unassigned, due 2027-03-31 (the repair clock's date, not 9 March plus 30), linked with role `leak_inspection`

### REF-41-AC3: closing a regulated-level work order follows A9
- **Given** a `ref_followup_test` work order of type `ref_inspection` with its checklist complete
- **When** Marcus closes it and later tries to change a checklist result
- **Then** the close seals the order, the change is refused (409, addenda only), and an addendum with reason is accepted; closing the `ref_leak_repair` order without `ref_failed_component` is refused 409 `wo_closeout_missing` at closeout (the Run 3 closeout convention)

> Amended 2026-11-24 (Orchestrator standing ruling 22:40, F1408, RS): the built closeout answers 409 wo_closeout_missing, the shared Run 3 behaviour, instead of 422. Disclosed deviation from the original wording "422 at closeout".

### REF-41-AC4: types and templates arrive as pack data, provisioned once
- **Given** an organization switching the pack on, then adopting a content version that changes only the `ref_leak_repair` description
- **When** the switch-on and the adopt run, each twice
- **Then** exactly two types and four templates exist (no duplicates), existing codes are not overwritten, the changed definition is a new template version (old orders keep the old one), and each provisioning step is audited; a template code that is not in the pack gives 422 from the route

### REF-41-AC5: permission and person-only (negative)
- **Given** a user without `work_orders.create` at Harbor, an API key and an import batch
- **When** each calls the work-orders route or the create service
- **Then** the user gets 403, the others are refused with `regulated_action_person_only`, and no work order exists

### REF-41-AC6: replay and duplicates
- **Given** Tom's request for a `ref_initial_test` order sent twice with the same `id`, and a second request without id for the same leak and role while the first is open
- **When** the calls arrive
- **Then** the first pair returns one order (second 200 replayed), the second request is 409 `open_duplicate` naming the first, and the exceedance record holds one link for that role and leak

### REF-41-AC7: isolation with negative control
- **Given** Alpha's exceedance, Ravi Shah (rights only at Depot South) and Nadia Cole (Bravo)
- **When** each lists the exceedance, creates a work order from it, or reads the repair order
- **Then** both get 404 with the same body; negative control NC1: Tom at Harbor creates the order, 200; NC2: Marcus reads the exceedance, 200

## Deferred

Checklist content is starter and `empty_allowed` (no standards text; the customer's procedure is added by the customer). Packet printing of the record is REF-66 (R6).
