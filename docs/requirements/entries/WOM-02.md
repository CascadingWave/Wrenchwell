---
id: WOM-02
title: "Work order header, numbering and assets"
module: "Work orders (WOM)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R7 (R7a red f66cc0f; R7 code commit); full suite 4111 passed (r7_full) with the one stale count fixed and re-run 47/47, frontend 776/776, E2E 168 (e2e_r7_full2 158 plus r7a/r7b/shell-ux1 re-run in full), 0 failed requests on 41 Run 3 pages, initial bundle 599.96 of 600 kB; on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3/work/s2_rows.md row WOM-02; docs/requirements/modules/cmms-business-requirements.md line 48; Run 3 Architecture Addendum v1 D1, D16"
parent: "WOM-02 (Module A). Evidence CMP 4/4; PR03 5.7, 6.10. Open question in source: numbering format per licensee."
decisions: ["Addendum D1", "Addendum D16", "BR D1"]
owner-overlap: "WOM-03 owns type, WOM-04 owns status, WOM-06 priority, WOM-12 per-asset outcomes (R4), WOM-40 custom fields, MOB-08 client ids"
screens: ["scr-wom-add", "scr-wom-detail", "scr-wom-list"]
components: []
---

# WOM-02 - Work order header, numbering and assets

## Requirement

Full source text: "A work order has: a unique human-readable number, title, description, one or more assets, location, type, priority, status, requester, assignees, due date, scheduled date, estimated hours, and custom fields. Optional estimated cost (used by WOM-34). A work order created offline gets a provisional ID; the final human-readable number is assigned at sync and the provisional ID is kept as an alias in the history."

Screens: scr-wom-add (create), scr-wom-detail (header), scr-wom-list (number column, search). Permission area: work_orders (view, create, edit).

NET-NEW: there is no work order table, service or screen [V grounding_A section 1: not found by work.?order, WorkOrder]. REUSE of existing infrastructure: numbering service `app.numbering_sequence` and NumberingService in Modules.Config (grounding_A section 1); its `applies_to` CHECK allows only `asset_short_code` and `import_batch`, so a new migration (M029 onward) widens it for `work_order` (additive, as M018 and M020 did) and seeds a row. Asset and location master REUSE (`app.asset`, `app.location_node`); the order carries one `work_order_asset` line per asset from R1 so WOM-12 needs no migration (Addendum D1).

Decision: no offline in 1a (online only, DR1/DE9). The number is assigned at creation. The header keeps a nullable `provisional_id` alias column and the history shows it, searchable, so the offline path of MOB-08 needs no later migration. Decision: drafts are Cancelled, never deleted (number gaps are an audit question). Decision (numbering format per licensee): prefix and digit count are admin settings in the numbering sequence; numbers are never reused.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: a number written on a paper tag must still find the order after any alias is added; the alias is searchable [V grounding_B1].
- Marcus Delacroix [SME]: gaps from deleted drafts are an audit question, so there is no delete action; drafts are cancelled [V grounding_B1; A9].
- Priya Nair [SME]: the number is generated per organization; the same number in two tenants must never cross [INF].
- Estimated cost is optional and feeds WOM-34 later; it is stored but not required [V].
- Numbering format per licensee is [U] until a practitioner confirms; the admin setting covers it.

## Acceptance

### WOM-02-AC1: Create with a unique number

- **Given** a planner with work_orders.create on scr-wom-add
- **When** they enter a title, type, priority, two assets and a location and save
- **Then** the work order gets the next human-readable number from the organization's sequence, both assets appear on the order, the requester and creator are recorded, and one audit event `workorders.workorder.created` is written

### WOM-02-AC2: Tenant isolation and site scope (negative)

- **Given** a work order in organization A and a user of organization B, and a user of A with no access to the order's site
- **When** each opens the order by id or searches its number
- **Then** B and the out-of-site user both get 404 with no hint it exists, and the same number issued in B belongs to B's own sequence

### WOM-02-AC3: Required fields refused

- **Given** the add form with no title or no asset
- **When** the user saves
- **Then** the save is refused with an inline error on each missing field and no number is consumed

### WOM-02-AC4: Provisional alias kept and searchable

- **Given** a work order carrying a provisional ID alias (client-generated, MOB-08)
- **When** a user searches the alias on scr-wom-list
- **Then** the order is found and its history shows the alias next to the final number

### WOM-02-AC5: Phone layout

- **Given** a technician or planner on a 320 px wide phone
- **When** they open scr-wom-add and scr-wom-detail
- **Then** the header fields stack without sideways scroll and the number, title, status and priority are visible without scrolling the page

## Out of scope here

Per-asset tasks, failures and downtime (WOM-12, R4); custom field definitions (WOM-40); approval by estimated cost (WOM-34); offline creation and sync (Run 8).

## Open questions

- Numbering format per licensee (source open question): the prefix and digits are admin settings; the default format is a Developer choice recorded in the data dictionary.

## Test notes

backend: numbering widening, alias column, no-delete guard. api: 404 across organizations and sites. isolation: new `work_order` tables with negative controls. e2e: create, search alias, 320 px (@phone).
