---
id: INV-18
title: "Direct purchase of a non-stock part for one work order"
module: "Parts, inventory and purchasing (INV) - Direct purchase"
priority: Should
phase: run5
slice: S4
status: Closed
resolved: 2026-11-08
source: "Business_Requirements/cmms-business-requirements-D-parts-inventory-purchasing.md INV-18; Runs/Run5/work/grounding_B.md section 1 INV-18, A5, DD7; grounding_A.md section 1.1; Addendum Run 5 D17, D16, D6"
parent: "INV-18 (Module D). Round R3."
decisions: ["Addendum D17", "Addendum D16", "Addendum D6", "Addendum D12", "RS2", "RS11", "A5 (grounding_B)"]
owner-overlap: "INV-23 (same approval and duty separation), INV-24 (receipt and record), WOM-18 and WOM-62 (cost and roll-up), INV-17 (non-catalogue parts), CloseoutService cost rules"
screens: ["scr-req-form", "scr-req-approve", "scr-wo-parts-panel"]
components: ["RequisitionKind direct", "DirectPurchaseRecorder", "PartLineSource direct"]
---

# INV-18 - Direct purchase

## Requirement

Full source text (Module D, controlling): "**Direct purchase** of a non-stock part for one work order; cost goes straight to the work order."

Screens: scr-req-form (kind Direct: one non-stock item, linked to exactly one work order), scr-req-approve, and scr-wo-parts-panel (existing screen, edit only: a direct line appears with source "direct" and no stock movement). Permission area: purchasing.create and purchasing.approve; the cost appears only for users with `work_orders.view_costs`.

REUSE (confirmed paths): table `app.work_order_part_line` and `PartLineService` (`backend/src/Wrenchwell.Modules.Work/WorkOrderPartLines.cs`, with the `source` CHECK widened in a new migration to add `direct`, as M049:391 added `pm`); `unit_cost_usd` column and the view-costs rule (grounding_A 1.1); the INV-23 state table and approval service; `CostRollup` (`backend/src/Wrenchwell.Modules.Work.Contracts/CloseoutContracts.cs:128-130`) which now takes issued and direct part costs per D6; closed-order rule `409 use_addendum`. NET-NEW: requisition kind `direct` (A5), the record-purchase action that writes the cost line, the `direct` line source. Decision A5 (grounding_B): a direct purchase is a requisition of kind direct for ONE non-stock item linked to ONE work order, subject to the same approval and duty separation, with no bypass (D17).

Decisions: on receipt or record (a purchase made at a counter is recorded with the receipt date and actual price) the cost goes straight to the work order as a part line with source direct and `unit_cost_usd` set; NO stock movement and NO ledger row is written, because the part never enters stock; a closed work order refuses a new direct line (use an addendum) and its cost is never altered; a direct purchase of a part that exists in the catalogue as a stocked part is refused with a message to issue from stock (duplicate guard); the cost joins the order cost roll-up and the project roll-up only for orders closed after this run (RS11).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified. Storeroom defaults are "orchestrator default, to confirm with a practitioner".

- Gwendolyn Hebert [SME]: "buy for the job" is a loophole unless it goes through the same approval; no receipt means no cost, and no stock means no ledger row [V grounding_B INV-18].
- Raymond Guidry [SME]: the technician sees the part on the job and who bought it, without a trip to the storeroom [INF].
- Cost on a work order closed earlier is never altered; variance posts outside (INV-14, Run 16) [V grounding_B A3].
- Whether a direct purchase under a small amount may skip approval is [U]; lean: no, approval is always required (RS2).
- Roles, audit, retention: RS. The requisition and the cost line are retained, never purged.

## Acceptance

### INV-18-AC1: Create a direct purchase for one work order

- **Given** an open work order at Site A and a Storeroom user with purchasing.create
- **When** they create a requisition of kind Direct with one non-stock item, quantity, estimated price and the work order
- **Then** the requisition stores kind direct and the work order link, one line only is allowed, a second line or a missing work order is refused inline, and `purchasing.requisition.created` is audited

### INV-18-AC2: Same approval and duty separation (negative)

- **Given** a Submitted direct requisition
- **When** the requester tries to approve it, then a Supervisor other than the requester approves
- **Then** the first is refused with a stable code unless the INV-23 small-site exception is recorded, the second is accepted, and no step is bypassed because the kind is direct

### INV-18-AC3: Cost goes straight to the work order with no stock movement

- **Given** an Approved direct requisition and the item purchased for 42.5000 USD
- **When** the purchase is recorded with the actual price and date
- **Then** the work order shows a part line with source direct and unit cost 42.5000, no `stock_transaction` row exists for it, no balance changes, and `purchasing.requisition.ordered` and `workorders.partline.added` are audited

### INV-18-AC4: Cost visibility

- **Given** a Technician without work_orders.view_costs and a Supervisor with it
- **When** both open the work order parts panel
- **Then** the Technician sees the part and no cost, the API omits the cost field, and the Supervisor sees the cost

### INV-18-AC5: Closed or cancelled work order refused (negative)

- **Given** a Closed work order and a Cancelled work order
- **When** a user records a direct purchase against each
- **Then** each is refused with 409 and use_addendum or a cancel message, nothing is written, and an order closed in Run 3 or 4 keeps its cost "Not available"

### INV-18-AC6: Duplicate of a stocked part refused

- **Given** a catalogue part that is stocked
- **When** a user creates a direct purchase naming that part
- **Then** the save is refused with a message to issue from stock or use a standard requisition

### INV-18-AC7: Cost in the roll-ups

- **Given** a work order closed after this run with a direct line of 42.5000 USD and issued parts of 10.0000 USD
- **When** the order cost and the project roll-up are read by a user with view_costs
- **Then** parts cost shows 52.50 USD, rounded half away from zero to cents, and an order with a used part line lacking a cost still shows "Not available"

### INV-18-AC8: Isolation and site scope (negative)

- **Given** a user of organization B and a user limited to Site A with a work order at Site B
- **When** each requests or creates a direct purchase for that order
- **Then** both get 404 with the missing-record body and nothing is stored

### INV-18-AC9: Idempotent record

- **Given** the record-purchase action sent twice with the same X-Client-Operation-Id
- **When** the second request arrives
- **Then** one part line exists and the first result is returned

## Out of scope here

Receipts against a PO for stocked parts (INV-24); variance posting to closed orders and FIFO (INV-14, Run 16); expense cards or a corporate card feed; vendor invoices (INV-25).

## Open questions

- Whether the actual price may exceed the approved estimate by a tolerance without re-approval (lean: same price-variance rule as INV-24, default 0 percent held).

## Test notes

unit: cost line rounding, kind and one-line rule. structural: `source` CHECK includes direct, no ledger write path from the direct recorder, events registered. integration: approval and duty separation, no ledger row, cost visibility, closed and cancelled refusal, duplicate-of-stocked refusal, 404 cases, idempotent retry. e2e (desktop): create, approve, record, see the line on the work order. frontend unit: form kind switch and one-line validation.

## Closure

Resolved in Run 5 R3: a direct purchase is a requisition of kind direct with exactly one line for one work order (422 at create otherwise), the same approval and duty separation as a standard requisition, and Record purchase adds one direct part line (state used, cost from the purchase) to the order with no stock movement; a closed, cancelled or declined order answers 409 use_addendum (K223).

Evidence: Run 5 round R3 on branch feature/20261107-wrenchwell-run5 (R3 commit; red against e00159b, green R3 integration 173/173, structural 88/88, E2E run5-r3 on the Developer stack). Disposition: resolved, verified by automated tests; not yet live-verified in an orchestrator walk (Gate 5).
