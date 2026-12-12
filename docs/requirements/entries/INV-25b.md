---
id: INV-25b
title: "Invoice status on the purchase order: recorded or differs from received value (information only)"
module: "Parts, inventory and purchasing (INV)"
priority: Should
phase: run16
slice: "B"
round: "R2"
status: Resolved
source: "Business requirements D INV-25; Run 16 scope B; grounding G1 findings 7, 10"
tag: NET-NEW read model
decisions: ["DD3", "RC4", "RS2"]
owner-overlap: "INV-25, INV-24 (receipt values), INV-14b (variance outside the closed record)"
screens: ["purchasing/orders/:id (badge and Vendor invoices section)", "purchasing/orders (list badge)"]
components: ["PurchaseOrderView.invoiceSummary", "PurchaseOrderListRow.invoiceStatus", "received value from accepted minus returned receipt lines"]
---

# INV-25b - Invoice status on the PO

## Requirement

The PO shows whether invoices are recorded and whether the goods invoiced differ from the received value. Information only: it blocks nothing and posts nothing.

## Grounding

Received value comes from receipt lines (accepted receive lines minus return lines; held and declined excluded) (`ReceivingService.cs:516-520, 342-355`; `M063` receipt line table). Prices are visible to `purchasing.order` or `purchasing.approve` at the site (`PurchasingAccess.cs:60-61`).

## Design

Spec 4.3: computed on read, no stored status. `none`, `recorded` (goods invoiced equals received value to the cent), `differs`. Numbers shown: goods, other, tax, total invoiced, received value, difference, percent. Freight, other and tax are shown, not compared. Null for callers without order prices.

## Acceptance

### INV-25b-AC1: recorded and differs
- **Given** PO-1007 with 10 units received at 12.00 (received value 120.00) and no invoice
- **When** invoice A with goods 120.00 is recorded, then invoice B (goods 12.00, a second invoice for one more unit not yet received) is recorded, then 1 unit is returned to the vendor
- **Then** status is `none`, then `recorded` (difference 0.00), then `differs` (goods invoiced 132.00 vs received value 120.00, difference 12.00, 10.0 percent), then after the return received value is 108.00 and the difference 24.00, with wording "Differs from received value"

### INV-25b-AC2: information only
- **Given** PO-1007 with status `differs`
- **When** the order is received further, closed, and a cancel is attempted on another differing PO with no receipts, and a held price-variance receipt is approved
- **Then** none of these actions is blocked or changed by the invoice status, no stock, cost or price row changes because of the status, and no event other than the action's own is written

### INV-25b-AC3: visibility and tenant isolation
- **Given** Hal with `purchasing.view` only, Gina with `purchasing.approve`, and organization Beta's PO with invoices
- **When** each opens PO-1007 and the PO list, and Hal also requests the PO's invoice list
- **Then** Hal sees no `invoiceSummary` and no list badge and gets 403 `invoice_not_visible` on the invoice routes, Gina sees the summary, a PO outside Gina's view sites answers 404, and Beta's PO and invoices never appear for Alpha users

## Resolution (Run 16 R2, Developer, 2026-12-04)
- Evidence (feature/20261204-wrenchwell-run16): red tests and schema 7fe28d5d (QA Engineer and Database Engineer subagents; M289 vendor_invoice, M290 vendor_invoice_line); code a5118d40, a1ba8c72 (record_invoice action), 01b01c3c (screens), 0a845448 (form label), walkthrough D8-D11. Forks F1808-F1811, F1832-F1843 in docs/requirements/run16-decision-register.md. IFileService limits cited: pdf/png/jpeg/csv/txt, 25 MB, extension and content checked, name sanitised (SA-R16-5).
- Red at 7fe28d5d (no service, routes or wiring): structural 6 failed of 140, integration 100 failed of 101. The 35 unit tests (InvoiceMath) were written after InvoiceMath existed and passed at red: not red-first (disclosed).
- Green: unit full 3334/3334; structural shards 159/159; integration Run16 160/160; siblings Run5 596/596, purchasing classes of Run6/Run7/Run9 98/98; frontend unit full 2677/2677 (purchasing-r16 19/19); frontend build 580.21 kB; E2E desktop run16-r2-invoice chain + negative and the walkthrough D1-D11 green on a fresh database (0 failed requests).
- Disposition: resolved, verified live on the Developer stack (fresh database); Gate 4 regression owed.
