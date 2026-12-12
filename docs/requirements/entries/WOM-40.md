---
id: WOM-40
title: "Custom fields on work orders"
module: "Work orders (WOM)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R2 (tests 93964c5, 452e1b2; code def71ab, 0478726, 97340f5; R2 close commit after 97340f5); integration Run3 529/529 and E2E run3-r2a, run3-r2b green on the Developer stack; resolved, not yet live-verified by the orchestrator R7: list column, filter (one custom field at a time) and CSV columns of custom fields built (WOM-37/38)."
source: "Runs/Run3/work/s2_rows.md row WOM-40; docs/requirements/modules/cmms-business-requirements.md line 113; CG-32"
parent: "WOM-40 (Module A). Evidence CMP 3/4; RES 2. Open: field-count limits."
decisions: ["Addendum D1", "BR PLT-36"]
owner-overlap: "WOM-03 required by type, WOM-37 filters, WOM-38 export, WOM-44 import, WRQ-11 request custom fields"
screens: ["scr-wom-add", "scr-wom-detail", "scr-wom-type-list"]
components: []
---

# WOM-40 - Custom fields on work orders

## Requirement

Full source text: "Admins define custom fields on work orders (text, number, date, pick-list, checkbox) and can make them required by type."

Screens: the existing custom field administration in Config (definitions), scr-wom-type-list (required by type), scr-wom-add and scr-wom-detail (entry and display). Permission area: work_orders (administer for definitions, edit for values).

REUSE: `app.custom_field_definition` (AppliesTo, Label, DataKind, Choices, Required, Active, SortOrder), `app.custom_field_value` (RecordType, RecordId, ValueText/Number/Date/Bool) and CustomFieldService in Modules.Config [V grounding_A section 11]. EXTEND: `applies_to` CHECK is `('asset','location_node')` (M008 is frozen), so a new migration widens it for `work_order` (additive, as M018/M020 did). NET-NEW: required-by-type mapping and the work order entry UI.

Decision: required custom fields are enforced at the point the type sets (creation, start or closeout), default closeout, so the phone create form stays short (Marcus Delacroix lens). Decision: a retired pick-list value stays on old orders and is not offered for new ones. Decision: an admin-set field-count limit per record type stops further definitions with a stated message (default seeded, source open question). Custom fields appear in exports and the API (WOM-38/37). Audit: existing `custom_field.*` events plus workorders.workorder.field_changed.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: required custom fields on the phone break the 3-tap target; require them at closeout only for types that need them [V grounding_B1].
- Priya Nair [SME]: custom fields appear in exports and API, so a field flagged sensitive must follow the same permissions [V].
- Definitions have no versioning in the current service (edited in place) [V grounding_A]; history of values is kept on the order.
- The field-count limit value is [U].

## Acceptance

### WOM-40-AC1: Required date field by type

- **Given** an administrator defines a required date field for type inspection
- **When** a user creates and closes an inspection order without it
- **Then** the order cannot pass the configured point until the field is filled, with an inline error on the field, and the definition is audited

### WOM-40-AC2: Pick-list retirement keeps history

- **Given** a pick-list field with a value used on old orders
- **When** the value is retired
- **Then** old orders still display it and new orders cannot choose it

### WOM-40-AC3: Limit and permission (negative)

- **Given** the field-count limit reached, and a Planner without work_orders.administer
- **When** an administrator adds another field and the Planner tries to define one
- **Then** the administrator is told the limit is reached and nothing is created, and the Planner gets 403

### WOM-40-AC4: Tenant isolation

- **Given** custom fields defined in organization A
- **When** an organization B user lists work order fields and values
- **Then** B sees only B's definitions and A's ids answer 404

### WOM-40-AC5: Phone entry

- **Given** a technician on a 320 px phone completing an order whose type needs a custom field at closeout
- **When** the closeout screen opens
- **Then** only the required fields are shown, one per row with the right keyboard (number, date), and a failed save keeps the typed values

## Out of scope here

Filters and export of custom fields (WOM-37/38, R7), import (WOM-44), request custom fields (WRQ-11).

## Open questions

- Field-count limit: source open question; seeded default, admin-changeable.

## Test notes

backend: CHECK widening, required-by-type point. api: 403, 404. e2e: required field at closeout, @phone.
