---
id: WOM-38
title: "Print a work order to PDF; export lists to CSV with formula neutralisation"
module: "Work Orders (WOM)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R7 (R7a red f66cc0f; R7 code commit); full suite 4111 passed (r7_full) with the one stale count fixed and re-run 47/47, frontend 776/776, E2E 168 (e2e_r7_full2 158 plus r7a/r7b/shell-ux1 re-run in full), 0 failed requests on 41 Run 3 pages, initial bundle 599.96 of 600 kB; on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Business_Requirements/cmms-business-requirements.md line 111; grounding_B1 WOM-38; Architecture Addendum Run 3 D19"
parent: "WOM-37 (lists), WOM-30 (closed order with addenda)"
decisions: ["D19", "D10", "D12"]
owner-overlap: "Export permission and audit belong to the export module; WOM-30 owns addenda content"
screens: ["scr-wom-print", "scr-wom-list"]
components: []
---

# WOM-38 - Print a work order to PDF; export lists to CSV with formula neutralisation

## Requirement

A work order prints to PDF (scr-wom-print): header data, steps, time, parts (placeholder lines only), signatures with their meaning, the checklist procedure revision, and addenda marked as addenda. Lists export to CSV, and a cell beginning with =, +, - or @ is escaped. REUSE: `Csv.Neutralise` in `backend/src/Wrenchwell.Modules.Imports/Csv.cs:159` (also guards tab and carriage return) and the export module (`Wrenchwell.Modules.Exports`, endpoints in `Wrenchwell.Api/Endpoints/RecordsEndpoints.cs`) with the `export` action in permissions (sensitive) and an `export.*` audit event. NET-NEW: the work order print layout and the PDF engine. Grounding A found no PDF library in the repository (grounded by search: pdf in csproj and props), so the Developer chooses an engine, checks its licence, and records the licence-register row; HTML print stylesheet with browser print is the fallback if no licence-clean engine fits (decision recorded, not a stop).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: the printed page is what an auditor holds, so it shows the procedure revision, signer, time and signature meaning, and the word "Addendum" on corrections [V grounding_B1 WOM-38].
- Priya Nair [SME]: exports respect row permissions and site scope, neutralise formulas, and are audited (who, which list, how many rows); the PDF carries no hidden fields the screen hides (cost fields for a role without cost view) [V grounding_B1 WOM-38; INF].
- Raymond Guidry [SME]: a closed order prints with its closed date and verifier; an open one is watermarked "Not closed" [INF].
- Whether the PDF is stored as a record or generated on demand is [U]; lean: generated on demand, not stored (RS: export touches retention).

## Acceptance

### WOM-38-AC1: Print shows the whole record

- **Given** a work order with steps, time entries, placeholder part lines, a signature and an addendum
- **When** a user with work_orders.view opens scr-wom-print and prints
- **Then** the output shows header, steps with results, time, parts, signature name/time/meaning, the procedure revision, and the addendum labelled "Addendum"

### WOM-38-AC2: CSV neutralises formulas

- **Given** a list where a title starts with =, +, - or @ (and a value starting with a tab)
- **When** the user exports the list to CSV
- **Then** each such cell is prefixed so it is text in a spreadsheet, other cells are unchanged, and one audit event `workorders.workorder.exported` records the filter and row count

### WOM-38-AC3: Permissions and scope (negative)

- **Given** a user without export permission, a site-limited user, and a user of organization B
- **When** each requests the CSV or the PDF of an order outside their grant
- **Then** the first gets 403, the second only rows of their sites (a named out-of-scope order gives 404), and B gets 404 with no hint

### WOM-38-AC4: Cost fields follow the role

- **Given** an Operator or Technician role without cost view
- **When** they print an order that has cost data
- **Then** the printed output and the CSV omit the cost fields, the same as the screen

### WOM-38-AC5: Phone

- **Given** a 320 px viewport
- **When** a technician opens scr-wom-print
- **Then** a Print action is offered, the preview wraps without horizontal scroll, and the export button is not shown to a role without export

## Out of scope here

XLSX export, report builder (Module G), storing PDFs as records.

## Open questions

- PDF engine choice and licence (grounded by search, none present): Developer decides and records.

## Test notes

backend: Neutralise reuse tests, export audit. api: 403/404. e2e: print preview content, CSV download. Visual check of the print layout is human-owed.
