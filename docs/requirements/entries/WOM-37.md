---
id: WOM-37
title: "Work order list: search, filters, sort, saved views, bulk actions"
module: "Work Orders (WOM)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R7 (R7a red f66cc0f; R7 code commit); full suite 4111 passed (r7_full) with the one stale count fixed and re-run 47/47, frontend 776/776, E2E 168 (e2e_r7_full2 158 plus r7a/r7b/shell-ux1 re-run in full), 0 failed requests on 41 Run 3 pages, initial bundle 599.96 of 600 kB; on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Business_Requirements/cmms-business-requirements.md line 110; grounding_B1 WOM-37 and section 3 item 10; Architecture Addendum Run 3 D19"
parent: "WOM-04 (status matrix), WOM-06 (priority clock), WOM-09 (assignment)"
decisions: ["D19", "D1", "D12"]
owner-overlap: "WOM-04 owns the transition matrix; WOM-06 owns the clock rule on reprioritize; the export is WOM-38"
screens: ["scr-wom-list", "scr-wom-bulk", "scr-wom-my-work"]
components: []
---

# WOM-37 - Work order list: search, filters, sort, saved views, bulk actions

## Requirement

The work order list (scr-wom-list) supports search, filters (status, priority, type, asset, location, assignee, date), server-side sort, saved views and bulk actions (assign, reprioritize, change status). Per Addendum D19 and grounding_B1 section 3 item 10, bulk status change is allowed only for transitions that need no signature and no verification; each order is evaluated separately, and refused orders are listed with the reason. Bulk results are shown on scr-wom-bulk (result list). Saved views are stored per user. REUSE: the standard table pattern with server sort and saved filters of the UI Standard; the per-user preference store `person_preference` (`backend/src/Wrenchwell.Modules.Identity/PersonPreferences.cs`) for saved views (this is why CO-A applies); the search/quick find shell. NET-NEW: the work order query endpoint, filters, bulk endpoint. Bulk actions can never sign, verify or close a safety-critical order.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: bulk reprioritize must follow the response clock rule (WOM-06) and log each change per order [V grounding_B1 WOM-37].
- Walter Fontaine [SME]: bulk actions can never sign, verify or close a safety-critical order [V grounding_B1 WOM-37].
- Priya Nair [SME]: every row the list returns passes the viewer's site scope and work_orders.view; bulk acts only on rows the user may change; a row outside scope is neither listed nor counted [INF].
- Rosalie Thibodeaux [SME]: on a phone the list is cards with the status first and no bulk bar; bulk is a desktop control [INF].
- RS note: saved views hold filters only, never record text (privacy of local storage, grounding_C).

## Acceptance

### WOM-37-AC1: Search, filter, sort and saved view

- **Given** orders in several statuses and a user with work_orders.view
- **When** they filter to status "In progress", sort by due date descending, and save the view as "My open"
- **Then** the list is filtered and sorted on the server, and reopening "My open" later restores filters and sort; the view belongs to that user only

### WOM-37-AC2: Bulk assign evaluates each order

- **Given** ten selected orders, two of them at a site where the user lacks work_orders.assign
- **When** the user bulk assigns a technician
- **Then** eight are assigned and two are refused with a reason each, the result list on scr-wom-bulk shows both groups, and one audit event `workorders.assignment.assigned` is written per assigned order

### WOM-37-AC3: Bulk status obeys the matrix and signatures

- **Given** a selection including an order that needs verification to Close, a safety-critical order, and an order that may go On hold with a reason
- **When** the user bulk changes status to Closed
- **Then** the first two are skipped and listed ("needs verification" / "safety-critical: signature required"), none is signed or closed, and the bulk reprioritize on the third logs one audit event per order and follows the WOM-06 clock rule

### WOM-37-AC4: Tenant and permission (negative)

- **Given** a user without work_orders.view, a user of organization B, and a user restricted to site X
- **When** each requests the list or posts a bulk action naming an order id of organization A or of site Y
- **Then** the first gets 403, the second and third get no such rows and 404 for named ids, with no counts disclosed

### WOM-37-AC5: Phone and long selection

- **Given** a 320 px viewport
- **When** the technician opens scr-wom-list (or scr-wom-my-work)
- **Then** rows render as cards with status and due date, the list has no horizontal scroll, and bulk controls are not offered

## Out of scope here

Filtering by custom fields (WOM-40, R2 dependency), export of the list (WOM-38), role-specific "my work" content (MOB-26).

## Open questions

- Maximum bulk selection size: Developer sets a cap (lean 100) and records it.

## Test notes

backend: bulk per-order evaluation, no signature or verify by bulk. api: 403/404 tenant and site. e2e: saved view roundtrip, bulk with mixed results, phone card list. Depends on CO-A (preference savepoint) because saved views write `person_preference`.
