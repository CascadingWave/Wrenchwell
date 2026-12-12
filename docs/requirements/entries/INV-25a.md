---
id: INV-25a
title: "Attach and download the vendor invoice document"
module: "Parts, inventory and purchasing (INV)"
priority: Should
phase: run16
slice: "B"
round: "R2"
status: Resolved
source: "Business requirements D INV-25; Run 16 scope B (attachment if the Run 4 pattern exists); grounding G1 finding 8, SA2"
tag: PARTIAL
decisions: ["DD3", "RC2", "SA2"]
owner-overlap: "INV-25, INV-25c (voided invoice keeps its file), file module (IFileService limits)"
screens: ["purchasing/orders/:id (Vendor invoices section)", "purchasing/orders/:id/invoices/new"]
components: ["POST .../invoices/{invoiceId}/document", "GET .../document/content", "IFileService.StoreUploadAsync", "app.vendor_invoice.file_object_id (write-once)", "event purchasing.invoice.document_attached"]
---

# INV-25a - Invoice document

## Requirement

The document of the invoice (scan or PDF received from the vendor) can be attached to the recorded invoice and downloaded by people who may see the invoice.

## Grounding

The only upload pattern in Purchasing is the insurance certificate: form upload, `IFileService.StoreUploadAsync`, `file_object_id` FK, content route with `nosniff`, sandbox CSP and `no-store` (`PurchasingEndpoints.cs:54-74`; `M062_Vendors.sql:140-194`). There is no PO attachment (SA2).

## Design

Spec 4.2: one file per invoice, write-once `file_object_id` guarded by a trigger; second attach 409 `invoice_document_exists`; voided invoice 409 `invoice_voided`; content route headers as the certificate route; audit `purchasing.invoice.document_attached`; downloads not audited (RC2). File limits and types are `IFileService`'s (cite at build).

## Acceptance

### INV-25a-AC1: attach once and download
- **Given** recorded invoice "NS-88412" without a document and Eve with `purchasing.order`
- **When** Eve uploads `NS-88412.pdf` (synthetic 20 kB file), uploads a second file, then downloads the document as Gina who has `purchasing.approve` at the site
- **Then** the first upload sets the document and audits `purchasing.invoice.document_attached` (file id, name, size), the second is 409 `invoice_document_exists` and stores nothing new, the download returns the file as an attachment with `X-Content-Type-Options: nosniff`, `Content-Security-Policy: default-src 'none'; sandbox` and `Cache-Control: private, no-store`

### INV-25a-AC2: refusals and tenant isolation
- **Given** a voided invoice, a held (quarantined) file, a view-only user Hal, and organization Beta
- **When** an upload targets the voided invoice, Hal uploads, a download of the held file is requested, and Beta requests Alpha's invoice document by id and via another PO's path
- **Then** the upload is 409 `invoice_voided`, Hal gets 403, the held file is 404, and both Beta requests answer 404 with the missing-record body; nothing is stored in any refused case

### INV-25a-AC3: concurrent attach
- **Given** two clerks uploading different files to the same recorded invoice at once
- **When** both requests run
- **Then** exactly one file is attached (the other request gets 409 `invoice_document_exists` and its stored upload is not linked), and the invoice row version moves once

## Resolution (Run 16 R2, Developer, 2026-12-04)
- Evidence (feature/20261204-wrenchwell-run16): red tests and schema 7fe28d5d (QA Engineer and Database Engineer subagents; M289 vendor_invoice, M290 vendor_invoice_line); code a5118d40, a1ba8c72 (record_invoice action), 01b01c3c (screens), 0a845448 (form label), walkthrough D8-D11. Forks F1808-F1811, F1832-F1843 in docs/requirements/run16-decision-register.md. IFileService limits cited: pdf/png/jpeg/csv/txt, 25 MB, extension and content checked, name sanitised (SA-R16-5).
- Red at 7fe28d5d (no service, routes or wiring): structural 6 failed of 140, integration 100 failed of 101. The 35 unit tests (InvoiceMath) were written after InvoiceMath existed and passed at red: not red-first (disclosed).
- Green: unit full 3334/3334; structural shards 159/159; integration Run16 160/160; siblings Run5 596/596, purchasing classes of Run6/Run7/Run9 98/98; frontend unit full 2677/2677 (purchasing-r16 19/19); frontend build 580.21 kB; E2E desktop run16-r2-invoice chain + negative and the walkthrough D1-D11 green on a fresh database (0 failed requests).
- Disposition: resolved, verified live on the Developer stack (fresh database); Gate 4 regression owed.
