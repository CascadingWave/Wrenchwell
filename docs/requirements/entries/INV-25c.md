---
id: INV-25c
title: "Void a recorded vendor invoice (kept, never deleted)"
module: "Parts, inventory and purchasing (INV)"
priority: Should
phase: run16
slice: "B"
round: "R2"
status: Resolved
source: "Business requirements D INV-25; Run 16 scope B (soft-delete or void rules follow PO and receiving patterns); grounding G1 findings 8, 9"
tag: NET-NEW
decisions: ["DD3", "RC3", "RS1"]
owner-overlap: "INV-25 (number reuse after void), INV-25a (file kept), INV-25b (status ignores voided)"
screens: ["purchasing/orders/:id (void dialog)"]
components: ["POST .../invoices/{invoiceId}/void", "vendor_invoice rules trigger (state, void columns write-once)", "event purchasing.invoice.voided"]
---

# INV-25c - Void an invoice

## Requirement

A wrongly recorded invoice is voided with a reason. It is kept with its lines and document, shown as voided, never deleted and never edited; the number can be recorded again.

## Grounding

No delete grant on purchasing tables; write-once state trigger pattern `M062_Vendors.sql:180-190`; reason helper `PurchasingText.Reason` (`ReceivingService.cs:213`); row-lock replay pattern `ReceivingService.cs:438-445`.

## Design

Spec 4.4: `purchasing.order` at the PO site, reason 3 to 300 characters, operation id; recorded to voided with DB-clock time and voider; voided is final (trigger WW001); the partial unique index frees the number; a correction is void and re-record (RC3). Void permission and separation of duties: RS1.

## Acceptance

### INV-25c-AC1: void with reason
- **Given** recorded invoice "NS-88412" with a document, status `differs` on PO-1007
- **When** Eve voids it with reason "Entered against the wrong order", then records "NS-88412" again with the correct amount
- **Then** the first invoice is `voided` with voided-at (database clock), voided-by Eve and the reason, its lines and file are kept and still readable, `purchasing.invoice.voided` is audited with the reason, the PO status ignores it, and the second record succeeds (number free again) with a new id

### INV-25c-AC2: refusals, replay and concurrency
- **Given** a voided invoice, a recorded invoice, and a user Hal without `purchasing.order`
- **When** the voided invoice is voided again, a 2-character reason is sent, Hal voids, the same void is retried three times with one operation id, and two clerks void the same invoice at once
- **Then** the second void is 409 `invoice_already_voided`, the short reason is 422, Hal gets 403, the retries return the voided view with 200 and one audit row, the concurrent pair gives one success and one 409, and no direct update of a voided row succeeds at the database (WW001) and no delete route or grant exists

### INV-25c-AC3: tenant isolation and no side effects
- **Given** organization Beta with invoices and PO-1007 in Alpha with received stock and posted costs
- **When** Beta's clerk voids by Alpha's invoice id, and Eve voids an Alpha invoice
- **Then** Beta's request is 404 (RLS) and changes nothing, and Eve's void changes no stock, `part_cost`, layer, work order line, closeout, receipt, PO total or price history row (content hashes before and after identical)

## Resolution (Run 16 R2, Developer, 2026-12-04)
- Evidence (feature/20261204-wrenchwell-run16): red tests and schema 7fe28d5d (QA Engineer and Database Engineer subagents; M289 vendor_invoice, M290 vendor_invoice_line); code a5118d40, a1ba8c72 (record_invoice action), 01b01c3c (screens), 0a845448 (form label), walkthrough D8-D11. Forks F1808-F1811, F1832-F1843 in docs/requirements/run16-decision-register.md. IFileService limits cited: pdf/png/jpeg/csv/txt, 25 MB, extension and content checked, name sanitised (SA-R16-5).
- Red at 7fe28d5d (no service, routes or wiring): structural 6 failed of 140, integration 100 failed of 101. The 35 unit tests (InvoiceMath) were written after InvoiceMath existed and passed at red: not red-first (disclosed).
- Green: unit full 3334/3334; structural shards 159/159; integration Run16 160/160; siblings Run5 596/596, purchasing classes of Run6/Run7/Run9 98/98; frontend unit full 2677/2677 (purchasing-r16 19/19); frontend build 580.21 kB; E2E desktop run16-r2-invoice chain + negative and the walkthrough D1-D11 green on a fresh database (0 failed requests).
- Disposition: resolved, verified live on the Developer stack (fresh database); Gate 4 regression owed.
