---
id: FLT-19
title: "History of inspection, repair and maintenance with date and nature, enforced at closeout"
module: "Pack B Fleet (FLT)"
priority: Must
phase: run13
slice: "F4"
round: "R3"
status: Resolved
source: "F4 file row FLT-19 (F4-C); grounding G3 (FLT-19, headline 4 and 8, gap FG13)"
tag: PARTIAL
decisions: ["Run 13 Addendum FL7", "Run 13 Addendum FL1", "Run 13 Addendum FL28", "WOM-42"]
owner-overlap: "WOM-03 and WOM-42 (work order types, occurred-at), AST-25 (vehicle timeline), FLT-12 (vehicle class), FLT-50 and FLT-51 (packet and file after disposal read this history)"
screens: ["Work order closeout (existing, missing-item list)", "Asset timeline (existing)"]
components: []
---

# FLT-19 - History with date and nature

## Requirement

**History of inspection, repair and maintenance with date and nature.** A work order on a fleet-class vehicle carries a "nature" value from a pack list (inspection, repair, maintenance) set by the work order type; closing without it is refused. The date shown on the vehicle timeline is the occurred-at date (WOM-42), not the server time. Extension point: WOM-03, WOM-42, AST-25.

Priority (F4 file): Must (Pack-1)

Source (F4 file): REG [V] 396.3(b)(3); CORE WOM-03, WOM-42, AST-25

Open question (F4 file): none

## Grounding

Tag: PARTIAL. REUSE: occurred-at and recorded-at on the work order status event, per-type required custom fields, the pack list mechanism. NET-NEW: a manifest key for a work order custom field, per-type value mapping, enforcement at closeout, and the work order timeline source.

- Occurred-at and recorded-at: `app.work_order_status_event.occurred_at`, `recorded_at` (`M030_WorkOrderCore.sql:167-168`, WOM-42).
- Required custom field per work order type "at create, start or closeout": `app.custom_field_type_requirement` (`M034_RequestCategoriesRouting.sql:176`), service `Work/WorkOrderCustomFields.cs`.
- A required-at-closeout custom field is stored but never enforced: the only callers of `MissingAsync` pass `Create` and `Start` (`WorkOrderCreation.cs:101`, `WorkOrderService.cs:319`, `WorkOrderCloseoutSupport.cs:144`); closeout missing-item kinds are what_was_done, self_cert_reason, signature, verification, step (`CloseoutService.cs:129-140,176`); `CustomFieldRequiredAt.Closeout` is at `Work.Contracts/WorkOrderContracts.cs:320`. This is core gap FG13 (not in the F4 gap list).
- No manifest key ships a work order custom field: `PackManifestKeys.Added` and the handler list have none (handlers listed in G3 FLT-19).
- Timeline: `TimelineEventTypes.Planned` lists `WorkOrder`, `Inspection`, `PartsUsed` (`Assets.Contracts/TimelineContracts.cs:54-55`) but no `ITimelineSource` for them is registered.

F4- findings:
- F4-FLT-19a: F4 says "closing without it is refused" as if the core enforced the closeout point; it does not (FG13). Enforcement is built here and applies to every custom field flagged required at closeout, not only `nature`.
- F4-FLT-19b: F4 cites AST-25 for the timeline; AST-25 is built (`docs/requirements/entries/AST-25.md`) but the work order source is registered nowhere. This entry registers it.

## Design

- Manifest key `custom_fields` (new pack content handler, provisioned at switch-on like `config_lists`; audited): item `{code: "nature", name, kind: choice, values: [inspection, repair, maintenance], entity: work_order, requirements: [{work_order_type, required_at: closeout, default_value}]}`. The pack list is the choice list; the per-type mapping is the `default_value` column below. Additive columns on `app.custom_field_type_requirement` (new migration, number assigned at build): `default_value text null` (value stamped at create for that type) and `asset_class_code text null` (the requirement applies only when the work order's asset is in that class tree, subclasses included, so the same work order type on a pump is not forced to carry a nature).
- Value rule: at work order create the type mapping stamps `nature` when the type maps; a type with no mapping leaves it empty and a person chooses it (required at closeout). A person may not change a mapped value after create unless they hold `work_orders.edit`.
- Enforcement at closeout (core fix, additive, FG13): `CloseoutService` builds closeout missing items by also calling `customFields.MissingAsync(..., [Closeout])`; each missing field becomes an item of kind `custom_field` naming the field code (for example `nature`), and the complete transition refuses with the existing closeout missing-items refusal. Existing organizations that already hold fields flagged required at closeout are enforced from the build date; the Developer lists the affected organizations and types in the build notes (blast radius; reversible by ruling).
- Timeline: `WorkOrderTimelineSource : ITimelineSource` (Work module, registered in `Hosting/WorkRegistration.cs`) emits one row per work order with event type `WorkOrder`; the shown date is the occurred-at of the Closed status event (or of the last status event while open), `recorded_at` shown as secondary text, the nature as detail. Permission: the existing asset timeline route (`assets.view`).
- Audit (same transaction, constants in `FleetMaintenanceEvents`, catalog rows): `workorders.nature.assigned` (value, source `type_mapping` or `person`, old and new), `config.customfield.provisioned` (at switch-on). Retention: no new record type (work orders keep their registered type; FLT-21 adds the vehicle retention policy).
- RS (retention and audit): the work order history is a 396.3(b)(3) record; the timeline never rewrites occurred-at.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: history is judged by date and nature; a repair dated by the server clock instead of the day the work happened is a finding [INF].
- Marcus Delacroix [SME]: a required field at closeout must show as a missing item, not as a surprise failure after the technician has left the bay.

## Acceptance

### FLT-19-AC1: nature comes from the type and closing without it is refused (source acceptance)
- **Given** organization Alpha, Fleet pack on at Depot North, work order type "Brake repair" mapped to nature `repair` for class vehicle, and an unmapped type "General service"
- **When** on 2027-03-02 Dana Whitfield creates work order WO-2027-0412 (type "Brake repair") and WO-2027-0413 (type "General service") on vehicle TRK-101, and a technician tries to complete WO-2027-0413 with all other closeout items done
- **Then** WO-2027-0412 carries nature `repair` from creation; WO-2027-0413 is refused with a closeout missing item of kind `custom_field` naming `nature`; after the technician chooses `maintenance` it completes

### FLT-19-AC2: the timeline shows occurred-at, not server time
- **Given** WO-2027-0412 completed with occurred-at 2027-03-02 16:10 (site America/Chicago) and recorded at 2027-03-03 07:05 site-local
- **When** Dana opens the asset timeline of TRK-101
- **Then** the row is dated 2027-03-02 16:10 with nature `repair`, and 2027-03-03 07:05 appears only as the recorded-at text

### FLT-19-AC3: the requirement is scoped to the vehicle class (negative control)
- **Given** the same type "Brake repair" used on a pump asset that is not in class vehicle
- **When** a technician completes that work order with no nature
- **Then** it completes (no missing item), and no `nature` value is stamped on it

### FLT-19-AC4: other required-at-closeout fields are now enforced (FG13)
- **Given** a custom field `inspection_ref` flagged required at closeout on type "Annual service" in organization Alpha
- **When** a technician completes a work order of that type with the field empty
- **Then** the completion is refused with the missing item `inspection_ref`; the build notes list the type among the affected existing configurations

### FLT-19-AC5: isolation with negative control
- **Given** Alpha's work orders and timeline rows, a user of organization Bravo, and an Alpha user whose site scope excludes Depot North
- **When** each calls the timeline of TRK-101 and the work order of WO-2027-0412
- **Then** both answer 404 with the same body as an unknown id and no row is visible; negative control NC1 (an in-scope Alpha user sees the row) and NC2 (an Alpha technician completes a work order, 200)

### FLT-19-AC6: audit is atomic
- **Given** work order creation for type "Brake repair"
- **When** the nature is stamped and the audit writer is forced to fail in a test
- **Then** the work order is not created and no `nature` value exists; on success one `workorders.nature.assigned` row with source `type_mapping` exists from the same transaction

## Deferred

None.
