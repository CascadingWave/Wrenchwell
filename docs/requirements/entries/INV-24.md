---
id: INV-24
title: "Purchase orders and receiving (partial receipts, over-receipt, returns, price variance)"
module: "Parts, inventory and purchasing (INV) - Purchase orders"
priority: Must
phase: run5
slice: S4
status: Closed
resolved: 2026-11-08
source: "Business_Requirements/cmms-business-requirements-D-parts-inventory-purchasing.md INV-24; Runs/Run5/work/grounding_B.md section 1 INV-24, A10, A15, section 5; grounding_A.md sections 2.9, 2.11; Addendum Run 5 D17, D5, D6, D29"
parent: "INV-24 (Module D). Round R3. PARTIAL by ruling RS4 (no PDF, no vendor email)."
decisions: ["Addendum D17", "Addendum D5", "Addendum D6", "Addendum D24", "Addendum D25", "Addendum D27", "Addendum D29", "RS2", "RS3", "RS4", "RS8", "A10", "A15 (grounding_B)"]
owner-overlap: "INV-23 (requisition and duty separation), INV-22 (vendor, insurance warning), INV-18 (direct purchase), INV-10 and INV-11 (on order and the receive transaction), INV-16 (expected date), WOM-18 (cost), INV-14 and INV-25 (1.1, hooks only), RPT-12 (Run 6)"
screens: ["scr-po-list", "scr-po-form", "scr-po-detail", "scr-po-print", "scr-wiz-po-receive", "scr-rcv-list"]
components: ["PurchaseOrderService", "PurchaseOrderStateTable", "ReceivingService", "PoPrintView (Labels HTML approach)", "ReceiptTolerance rule set", "PartPriceRecorder"]
---

# INV-24 - Purchase orders and receiving

## Requirement

Full source text (Module D, controlling): "**Purchase orders**: created from requisitions, sent as PDF and email, linked to work orders, with partial receipts and receipt records. USD only; tax as a line amount. **Acceptance (PR03 5.6):** *partial receipt:* the order stays open for the balance; *over-receipt:* accepted only up to an admin-set tolerance, otherwise held for approval; *returns:* a return to vendor is a transaction that reduces stock and the order's received quantity; *price variance:* a received price differing from the order beyond an admin-set tolerance needs approval and posts as a variance; the cost on a closed work order is never altered (INV-14)."

**PARTIAL by ruling RS4.** There is no PDF library (D58) and no outbound email to vendors (D27, PLT-04 no-egress, no new licence). Run 5 delivers the PO as a print-ready HTML view (scr-po-print) plus a CSV, and a recorded send action (who, when, method: printed, handed over, emailed outside the product). "Sent as PDF and email" is NOT delivered; this is listed in the Gate 5 package and the not-walked list. Everything else in the row text is built.

Screens: scr-po-list, scr-po-form (header, lines, revision), scr-po-detail (state, receipts, revisions, send record), scr-po-print, scr-wiz-po-receive (EXISTS, SCR-WIZ-008, `design/ui-spec/scr-wiz-po-receive.html`, extended, route `/receiving/new/step/:n`), scr-rcv-list. Permission area: purchasing (view, create, edit, approve, order, receive, export). Receiving also needs inventory.receive. Phone layout at 320 px for receiving.

REUSE (confirmed paths): wizard shell `frontend/src/app/shell/wizard/` and strings `core/strings/wizard.ts`; Labels HTML print approach `backend/src/Wrenchwell.Modules.Labels/LabelDocuments.cs:9`; numbering `INumberingService` with new kinds purchase_order (PO-) and receipt (RCV-) in M063 (6 digits, grounding_A 2.13); the idempotency table and `X-Client-Operation-Id` (`backend/src/Wrenchwell.Api/Infrastructure/ClientOperations.cs`); `CsvText` writer for the PO CSV (`backend/src/Wrenchwell.Modules.Work/WorkExports.cs`); state-table template `WorkOrderStateTable.cs`; the stock ledger and moving average from R1 (D5, D6). NET-NEW: `purchase_order`, `purchase_order_line`, `purchase_order_revision`, `po_receipt`, `po_receipt_line` (M063), tolerance rule data (`purchasing.receiving` set, default 0 percent), the state table, the send record, scr-po-* and scr-rcv-list. Grounded by search: purchase, requisition, PO, receiving, invoice (none on disk beyond the planned mockup).

State table, purchase order (Draft > Approved > Sent > Partially received > Received > Closed | Cancelled; revision after Sent): Draft to Approved (purchasing.approve or inherited from an approved requisition, requester not the approver, RS2), Approved to Sent (purchasing.order, records method), Sent to Partially received and Received (receipt accepted), any open state to Cancelled (reason; refused with receipts unless returned), Received to Closed (purchasing.edit). A change after Sent increments the revision number, needs a reason and re-notifies the receiver. Receipt line (Held > Accepted | Returned). Events: `purchasing.order.created`, `.approved`, `.sent`, `.revised`, `.received_partial`, `.received`, `.closed`, `.cancelled`; `purchasing.receipt.created`, `.held`, `.accepted`, `.returned`; `purchasing.price.recorded`; `purchasing.export.created`.

Decisions (Addendum D17, D6): over-receipt beyond tolerance (default 0 percent) and price variance beyond tolerance (default 0 percent) are HELD for approval (RS3); each Accepted receipt line posts one `receive` ledger transaction in the same unit of work and updates the part's moving-average cost and `part_price`; a return to vendor is a negative receipt line linked to the receipt, posting a compensating ledger row; receiving against a Closed or Cancelled PO is refused; duplicate receipts are guarded by the idempotency key; the receiver differs from requester and approver unless the INV-23 exception is recorded; the cost on a work order closed earlier is never altered.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified. Storeroom defaults are "orchestrator default, to confirm with a practitioner".

- Gwendolyn Hebert [SME]: every quantity must be explained by a transaction; the receipt is the transaction, a PO line edit never moves stock [V grounding_B INV-11].
- Gwendolyn Hebert [SME]: on order drops by the received quantity and rises again by a return; a short ship leaves the balance open as a backorder [V grounding_B INV-24 failure modes].
- Rosalie Thibodeaux [SME]: receiving happens at the dock on a phone; the receive step must work at 320 px with typed entry [INF].
- Walter Fontaine [SME]: the approver and the receiver are different people; a held over-receipt is the record that someone looked [INF].
- Tax is a line amount, not a rate; no GL posting and no vendor invoice match (INV-25, 1.1) [V Module D].
- Tolerance 0 percent (strictest), moving-average cost, the HTML print view and the recorded send are orchestrator defaults and RS rulings, to confirm [SME].
- Roles, audit, retention, export: RS. POs, receipts and ledger rows are retained, never purged (D25, RS8). Cost columns need `view_costs`.

## Acceptance

### INV-24-AC1: PO from an approved requisition

- **Given** an Approved requisition for vendor V1 with two lines
- **When** a user with purchasing.order creates the PO
- **Then** a PO-nnnnnn in Draft carries the lines, vendor, ship-to storeroom, price, expected date and optional work order link, the requisition becomes Ordered, tax is a line amount in USD, and `purchasing.order.created` and `purchasing.requisition.ordered` are audited

### INV-24-AC2: Approve and record the send (partial by RS4)

- **Given** a Draft PO
- **When** an approver other than the creator approves it and a user records the send with method "handed over"
- **Then** the state is Sent with who, when and method stored, scr-po-print renders a self-contained print-ready HTML view and a CSV download works, no PDF is generated, no email to the vendor is sent or queued, and the vendor contact address is not logged

### INV-24-AC3: Partial receipt and backorder

- **Given** a Sent PO line of 100 units
- **When** a receiver records a receipt of 60
- **Then** the receipt is Accepted, one `receive` ledger transaction of 60 is posted, on order shows 40, the PO is Partially received with `purchasing.order.received_partial` audited, and the balance stays open as a backorder

### INV-24-AC4: Final receipt closes the balance

- **Given** the PO above with 40 outstanding
- **When** the receiver records 40
- **Then** the PO becomes Received with `purchasing.order.received`, on order is zero, and a manual close moves it to Closed

### INV-24-AC5: Short ship

- **Given** a Sent PO line of 100 and a shipment marked final with 90 delivered
- **When** the receiver records 90 and marks the line short-shipped with a reason
- **Then** 90 are received, the line shows a shortfall of 10 with the reason, and the PO can be closed with the shortfall recorded

### INV-24-AC6: Over-receipt held at 0 percent tolerance

- **Given** a PO line of 100 and tolerance 0 percent
- **When** the receiver records 105
- **Then** the whole receipt line is Held with `purchasing.receipt.held`, no ledger transaction is posted, on hand is unchanged, an approver is notified, and when the admin sets tolerance 10 percent a receipt of 105 is accepted directly

### INV-24-AC7: Held receipt approved or returned

- **Given** a Held over-receipt
- **When** an approver other than the receiver accepts it, or returns the excess
- **Then** acceptance posts the `receive` transaction and audits `purchasing.receipt.accepted`, and return posts nothing or a compensating row and audits `purchasing.receipt.returned`, and the receiver cannot approve their own held line

### INV-24-AC8: Price variance held

- **Given** a PO line priced 5.0000 USD and tolerance 0 percent
- **When** a receipt line shows 5.2500 USD
- **Then** the line is Held, a variance of 0.2500 per unit is recorded as data on the receipt line, acceptance by an approver posts the receipt at the received price, updates the moving average and writes a `part_price` row (`purchasing.price.recorded`), and a work order closed earlier keeps its cost unchanged

### INV-24-AC9: Return to vendor

- **Given** a received line of 60 and 5 damaged units
- **When** the receiver records a return of 5 against the receipt
- **Then** a negative receipt line linked to the original is created, a compensating ledger transaction reduces on hand by 5, the PO line's received quantity drops to 55 and on order rises by 5, and a return that would drive on hand below zero follows the negative-stock rule (refused by default)

### INV-24-AC10: Receiving against a closed or cancelled PO is refused (negative)

- **Given** a Closed PO and a Cancelled PO
- **When** a receiver tries to receive against each
- **Then** each is refused with a stable error code and 409, nothing is stored, and no ledger row is posted

### INV-24-AC11: Duplicate receipt is idempotent

- **Given** a receipt submitted twice with the same X-Client-Operation-Id, and a timed-out request retried
- **When** the second request arrives
- **Then** the first result is returned, one receipt and one ledger transaction exist, and on hand rose once

### INV-24-AC12: PO revision after Sent

- **Given** a Sent PO and a changed quantity or price on a line
- **When** a user saves the change with a reason
- **Then** the revision number increments, the earlier revision stays readable, `purchasing.order.revised` is audited with old and new values, the print view shows the revision, a revision that lowers a line below the received quantity is refused, and received lines are not rewritten

### INV-24-AC13: Duty separation at receiving

- **Given** a PO whose requester and approver are known
- **When** the requester, then the approver, then a third person tries to receive
- **Then** the first two are refused unless the INV-23 small-site exception is on and recorded, and the third is accepted

### INV-24-AC14: Wrong unit on receipt

- **Given** a part purchased in cases of 12 with an exact conversion factor and an issue unit each
- **When** the receiver records 3 cases
- **Then** 36 each are posted in exact decimals, a unit change after the first transaction is refused, and 0.1 x 10 equals 1 exactly in the conversion test

### INV-24-AC15: Receive on a 320 px phone

- **Given** scr-wiz-po-receive at 320 px
- **When** a storeroom user searches the PO, enters quantities by typing, and confirms
- **Then** each step fits without horizontal scroll, the main action stays in the same place, and the receipt posts once

### INV-24-AC16: Isolation, site and permission (negative)

- **Given** a user of organization B, a user without purchasing.receive, and a PO shipped to a storeroom of Site B read by a Site A user
- **When** each requests, receives against or exports the PO
- **Then** B and the Site A user get 404 with the missing-record body, the user without the verb gets 403, and nothing is stored

### INV-24-AC17: Cost columns and export

- **Given** a user with purchasing.export but not view_costs
- **When** they export POs
- **Then** the CSV omits unit price and totals, is formula-neutral with UTF-8 BOM, follows the caller's site filter, and one `purchasing.export.created` event records the filter and row count with no rows

## Out of scope here

PDF generation and email to vendors (PARTIAL by RS4, D58, D27); vendor invoices and three-way match (INV-25, 1.1); FIFO costing and variance posting to a closed order (INV-14, Run 16); ERP connector (PLT-33); vendor portal.

## Open questions

- Whether a 0 percent default tolerance is workable for bulk consumables (lean: yes as the strict default; the admin sets a tolerance).
- Whether a PO revision after receipts needs a second approval (lean: re-approval by a person other than the editor when the total rises).

## Test notes

unit: receive arithmetic and moving average with exact decimals, tolerance rules, state table. structural: SQL CHECK matches the state table, no PDF package or outbound mail call (NoEgressAndNoLicenceTests), event names registered, verbs in four places, no DELETE grant, migration lock entry. integration: every AC above, parallel double receipt and double issue of the same last unit, closed-PO refusal, revision, held then accepted, idempotent retry, site and tenant 404, export audit, isolation classes with negative controls for the five new tables. e2e (desktop plus 320 px phone for the receive wizard): create, approve, send, receive partial then final, hold an over-receipt. frontend unit: wizard steps and the held banner.

## Closure

Resolved in Run 5 R3: purchase orders only from approved requisitions; partial receipts with backorder; over-receipt and price variance held at 0 percent tolerance; return to vendor; receiving on a closed or cancelled order refused; a duplicate receipt is idempotent; receive rows on the ledger with the moving average; print view (HTML), CSV and a recorded send. No vendor email and no PDF library.

Evidence: Run 5 round R3 on branch feature/20261107-wrenchwell-run5 (R3 commit; red against e00159b, green R3 integration 173/173, structural 88/88, E2E run5-r3 on the Developer stack). Disposition: resolved, verified by automated tests; not yet live-verified in an orchestrator walk (Gate 5).
