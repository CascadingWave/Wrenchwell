---
id: INV-25d
title: "Vendor invoice screens: PO section, record form and invoice list"
module: "Parts, inventory and purchasing (INV)"
priority: Should
phase: run16
slice: "B"
round: "R2"
status: Resolved
source: "Business requirements D INV-25; Run 16 scope B; grounding G1 finding 12"
tag: PARTIAL
decisions: ["DD3", "RS2"]
owner-overlap: "INV-25, INV-25a, INV-25b, INV-25c"
screens: ["purchasing/orders/:id", "purchasing/orders/:id/invoices/new", "purchasing/invoices"]
components: ["po-detail.ts Vendor invoices section", "po-invoice.ts (lazy)", "inv-list.ts (lazy)", "pur-models.ts", "pur-strings.ts invoices block", "purchasing.routes.ts", "GET /purchasing/invoices"]
---

# INV-25d - Invoice screens

## Requirement

People who record and read invoices have a place on the PO, a form to record one, and a list across orders. Matching and payment are stated to happen in the customer's accounting system.

## Grounding

`po-detail.ts` section blocks (`:88-126`), models and strings files, lazy routes (`purchasing.routes.ts`, not re-read), forms use `leaveGuard` and inline field errors (existing form pattern `po-form.ts`).

## Design

Spec 4.6: header badge and "Vendor invoices" section (numbers, table, Record and Void buttons with plain blocked reasons from `BlockedReasons`), lazy `po-invoice.ts` form with lines grid, "Enter one amount instead" toggle, live total, file picker (invoice then file, failed upload reported while invoice stays recorded), lazy `inv-list.ts` with filters (vendor, state, dates, search). No new library; lazy chunks; bundle budget untouched. Cross-order list query applies site filtering in the query (spec 4.5).

## Acceptance

### INV-25d-AC1: record flow on the PO
- **Given** Eve on PO-1007 (sent, received) in the desktop app
- **When** she opens "Record invoice", enters number, dates, one amount 120.00 and tax 9.60 with the amount-only toggle, attaches a file and saves
- **Then** the PO shows the invoice row with total 129.60, status badge `recorded`, a document link, the note that matching and payment happen in the accounting system, and the form shows field errors inline (number empty, date in the future) without storing anything, with no console error

### INV-25d-AC2: list, filters, visibility
- **Given** invoices on POs at two sites, Gina with order prices at site A only, Hal view-only
- **When** Gina opens `purchasing/invoices` and filters by vendor and by state voided, and Hal opens the route
- **Then** Gina sees only site A invoices (query-filtered, paging counts match), the filters narrow the rows, Hal sees the page with a plain "You cannot see invoice amounts" state and no rows, and a site B PO link from a crafted URL answers 404

### INV-25d-AC3: blocked reasons and void dialog
- **Given** a draft PO and a cancelled PO, and a recorded invoice
- **When** Eve opens each PO and opens the void dialog on the invoice
- **Then** "Record invoice" is disabled with the reason (not available until the order is approved; not available on a cancelled order), the void dialog requires a reason of 3 or more characters and cancels cleanly, and a retried submit does not double-void

## Resolution (Run 16 R2, Developer, 2026-12-04)
- Evidence (feature/20261204-wrenchwell-run16): red tests and schema 7fe28d5d (QA Engineer and Database Engineer subagents; M289 vendor_invoice, M290 vendor_invoice_line); code a5118d40, a1ba8c72 (record_invoice action), 01b01c3c (screens), 0a845448 (form label), walkthrough D8-D11. Forks F1808-F1811, F1832-F1843 in docs/requirements/run16-decision-register.md. IFileService limits cited: pdf/png/jpeg/csv/txt, 25 MB, extension and content checked, name sanitised (SA-R16-5).
- Red at 7fe28d5d (no service, routes or wiring): structural 6 failed of 140, integration 100 failed of 101. The 35 unit tests (InvoiceMath) were written after InvoiceMath existed and passed at red: not red-first (disclosed).
- Green: unit full 3334/3334; structural shards 159/159; integration Run16 160/160; siblings Run5 596/596, purchasing classes of Run6/Run7/Run9 98/98; frontend unit full 2677/2677 (purchasing-r16 19/19); frontend build 580.21 kB; E2E desktop run16-r2-invoice chain + negative and the walkthrough D1-D11 green on a fresh database (0 failed requests).
- Disposition: resolved, verified live on the Developer stack (fresh database); Gate 4 regression owed.
