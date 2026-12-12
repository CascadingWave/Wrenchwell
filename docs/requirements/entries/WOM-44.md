---
id: WOM-44
title: "Import historical work orders from CSV"
module: "Work Orders (WOM)"
priority: Should
phase: run3
slice: S2
status: Closed
resolution: "R7 (R7a red f66cc0f; R7 code commit); full suite 4111 passed (r7_full) with the one stale count fixed and re-run 47/47, frontend 776/776, E2E 168 (e2e_r7_full2 158 plus r7a/r7b/shell-ux1 re-run in full), 0 failed requests on 41 Run 3 pages, initial bundle 599.96 of 600 kB; on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Business_Requirements/cmms-business-requirements.md line 116; grounding_B1 WOM-44 and section 3 item 20; Architecture Addendum Run 3 D1, D19"
parent: "WOM-02 (work order), WOM-30 (closed orders), WOM-42 (occurred-at)"
decisions: ["D1", "D19"]
owner-overlap: "The import service owns validation and error report; KPI exclusion is enforced by Module G later"
screens: ["scr-wom-import-wizard", "scr-wom-list", "scr-wom-detail"]
components: []
---

# WOM-44 - Import historical work orders from CSV

## Requirement

An administrator imports historical work orders from CSV (scr-wom-import-wizard) with validation and a downloadable error report. Imported orders carry `imported = true`, are shown as unsigned, and are marked excluded from KPIs by default. REUSE: the import service and the template mechanism (`backend/src/Wrenchwell.Modules.Imports/ImportService.cs`, `Imports.Contracts/ImportContracts.cs`, `IImportTemplate`, and the `platform.import_template` table seeded in `system-seed.json`; examples `Wrenchwell.Modules.Assets/AssetImportTemplates.cs`), and `Csv.Neutralise` for the error file. NET-NEW: a work order import template (columns, mapping to assets by asset number, types, statuses, occurred-at dates) and the `imported` flag (already in the D1 header). The KPI exclusion is stored now and enforced when reports exist (grounding_B1 section 3 item 20). Imported orders are history only: Closed, sealed like other closed orders, never signed.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: imported records are unsigned and must never look signed; the badge reads "Imported, unsigned" and no signature meaning is shown [V grounding_B1 WOM-44].
- Anil Raman [SME]: legacy "Misc Equipment" history must map to a real asset or be refused; no catch-all asset is created [V grounding_B1 WOM-44].
- Priya Nair [SME]: the import runs under the importer's site scope; rows naming assets the user cannot edit are rejected with a reason; formulas in text cells are neutralised [INF].
- Occurred-at comes from the file; recorded-at is the import time (WOM-42) [INF].

## Acceptance

### WOM-44-AC1: Valid rows load, invalid rows reported

- **Given** a CSV of 20 rows, 3 invalid (unknown asset, bad date, missing type)
- **When** an administrator imports it
- **Then** 17 orders load, 3 are listed in an error report with row number and reason, and one audit event `workorders.import.completed` records counts and the file name

### WOM-44-AC2: Imported flag, unsigned, history status

- **Given** an imported order
- **When** a viewer opens scr-wom-detail or scr-wom-list
- **Then** it shows "Imported, unsigned", has no signature block, is Closed and read-only, and the KPI-exclusion marker is stored true

### WOM-44-AC3: Permission, scope and tenant (negative)

- **Given** a user without work_orders.administer, a user at site X importing a row for an asset at site Y, and a user of organization B
- **When** each tries to import
- **Then** the first gets 403, the second gets that row rejected with a reason, and no row ever attaches to an asset of another organization

### WOM-44-AC4: Repeat import and edit

- **Given** the same file imported twice
- **When** the second import runs
- **Then** the user is warned about duplicates by an external reference column, duplicates are skipped and listed, and imported orders cannot be edited afterwards except by addendum (WOM-30)

### WOM-44-AC5: Formula text in the file

- **Given** a description cell starting with =, +, - or @
- **When** the error report or a later export is produced
- **Then** the cell is neutralised in the file and stored as plain text

## Out of scope here

KPI exclusion enforcement (Module G), importing attachments, importing open orders.

## Open questions

- Duplicate key column name (external reference): Developer decides and documents in the template.

## Test notes

backend: template validation, flags. api: 403/404. e2e: wizard happy path and error report. Isolation suite covers any new import staging table.
