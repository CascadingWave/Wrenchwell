---
id: INV-25
title: "Record a vendor invoice against a purchase order (header, lines or one amount, tax as a line)"
module: "Parts, inventory and purchasing (INV)"
priority: Should
phase: run16
slice: "B"
round: "R2"
status: Resolved
source: "Business requirements D INV-25, DD3; Run 16 scope B; grounding G1 findings 8 to 11"
tag: NET-NEW tables on REUSED patterns
decisions: ["DD3", "RC1", "RC3", "RS1", "RS2"]
owner-overlap: "INV-25a (document), INV-25b (PO status), INV-25c (void), INV-25d (screens), INV-24 (receiving, never changed), INV-14 (posted cost never changed)"
screens: ["purchasing/orders/:id/invoices/new", "purchasing/orders/:id (Vendor invoices section)"]
components: ["POST /purchasing/orders/{id}/invoices", "app.vendor_invoice (M290)", "app.vendor_invoice_line (M291)", "PurchaseOrderInvoices service", "event purchasing.invoice.recorded"]
---

# INV-25 - Record a vendor invoice

## Requirement

Invoices are recorded against a purchase order (light): header, lines or one amount, tax as a line amount, USD only, vendor invoice number (unique per vendor), dates. No matching engine, no payment, no accounting entries. The invoice never changes stock or posted work order cost.

## Grounding

PO verbs and 404/403 pattern `PurchasingAccess.cs:74-84`; order prices `:60-61`; replay `ReceivingService.cs:438-445`; PO lock `:89`. Highest migration M283; tables start at M290 (R1 holds M284 to M289).

## Design

Spec 3.1, 3.2, 4.1, 5, 6, 7. `purchasing.order` at the PO site; lines form or amount-only form; server computes totals; number unique per vendor among recorded invoices; PO states approved to closed; operation id replay; audit `purchasing.invoice.recorded` in the same transaction; no other table is written.

## Acceptance

### INV-25-AC1: record with lines and tax
- **Given** PO-1007 (vendor Northline Supply, sent, received 10 units at 12.00 = 120.00), clerk Eve with `purchasing.order` at the PO's site, site date 2027-03-15
- **When** Eve records invoice "NS-88412" dated 2027-03-12, due 2027-04-11, with a goods line 120.00, a freight line 9.50 and a tax line 10.40
- **Then** the invoice is stored with goods 120.00, other 9.50, tax 10.40, total 139.90 computed on the server, state recorded, recorded-at from the database clock, `purchasing.invoice.recorded` is audited with Eve's id and the PO's site, and no stock, cost or PO row changes

### INV-25-AC2: validation and refusals
- **Given** PO-1007 sent, a cancelled PO-1003 and a draft PO-1009
- **When** Eve sends a future invoice date (2027-03-16), a due date before the invoice date, an amount 12.345, a tax-only invoice, a line naming another PO's line, then records on PO-1003 and PO-1009
- **Then** each of the first five is 422 with the field named and nothing is stored, and the last two are 409 `invoice_po_state`

### INV-25-AC3: number uniqueness per vendor, tenant and replay
- **Given** invoice "NS-88412" recorded for Northline, another Northline PO-1011, vendor Harbor Parts, and organization Beta with its own vendor of the same name
- **When** Eve records "ns-88412 " (case and spaces differ) on PO-1011, records "NS-88412" on a Harbor PO, Beta records "NS-88412", Eve retries one record five times with one operation id, and two clerks send "NS-90001" at once
- **Then** the first is 409 `invoice_number_taken` (number named, no foreign record details), the second and third succeed, the five retries leave one invoice (replay returns the first with 200), the concurrent pair gives one 201 and one 409, and an operation id reused for another PO is 422 `operation_id_reused`

## Resolution (Run 16 R2, Developer, 2026-12-04)
- Evidence (feature/20261204-wrenchwell-run16): red tests and schema 7fe28d5d (QA Engineer and Database Engineer subagents; M289 vendor_invoice, M290 vendor_invoice_line); code a5118d40, a1ba8c72 (record_invoice action), 01b01c3c (screens), 0a845448 (form label), walkthrough D8-D11. Forks F1808-F1811, F1832-F1843 in docs/requirements/run16-decision-register.md. IFileService limits cited: pdf/png/jpeg/csv/txt, 25 MB, extension and content checked, name sanitised (SA-R16-5).
- Red at 7fe28d5d (no service, routes or wiring): structural 6 failed of 140, integration 100 failed of 101. The 35 unit tests (InvoiceMath) were written after InvoiceMath existed and passed at red: not red-first (disclosed).
- Green: unit full 3334/3334; structural shards 159/159; integration Run16 160/160; siblings Run5 596/596, purchasing classes of Run6/Run7/Run9 98/98; frontend unit full 2677/2677 (purchasing-r16 19/19); frontend build 580.21 kB; E2E desktop run16-r2-invoice chain + negative and the walkthrough D1-D11 green on a fresh database (0 failed requests).
- Disposition: resolved, verified live on the Developer stack (fresh database); Gate 4 regression owed.
