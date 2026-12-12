---
id: ONB-R7-3
title: "Labels: location labels, list entry points and onboarding links (assets, parts and bins already print)"
module: "Labels; Locations; Platform onboarding"
priority: Should
phase: run7
slice: S6
status: Resolved
source: "Business_Requirements PLT-54 ('QR and barcode label printing'); CR-06; Run 6 PLT-54 deferral; grounding_B.md ONB-R7-3; code Modules.Labels/LabelService.cs, CodeRenderer.cs, LabelDocuments.cs, LabelsBaseline.cs, Modules.Inventory/InventoryAdmin.cs:245-289, Api/Endpoints/LabelEndpoints.cs:23-38, frontend features/labels/label-print.ts, features/parts/prt-label.ts, features/locations/locations.ts:600"
parent: "PLT-54 (Run 6 partial), AST-24 (Run 1 labels), INV-08/09 (Run 5 part labels). Round R3 (onboarding). SHRUNK after grounding."
decisions: ["RB-10", "Run 5 F9 (no print record for parts)", "D58 (no PDF)"]
owner-overlap: "AST-24, AST-04 S5 (scan), INV-08, INV-09, ONB-R7-4 (first-steps labels step), ONB-R7-6 (location list actions)"
screens: ["scr-ast-location-list", "scr-ast-label-print", "scr-wiz-onboarding"]
components: ["LabelService (REUSE: formats, renderer, branding)", "LocationLabelService (new, Modules.Labels)", "ICodeRenderer (REUSE)", "InventoryLabelService (REUSE pattern)", "locations list page (REUSE)", "onboarding page (REUSE)"]
---

# ONB-R7-3 - Labels (shrunk)

## Requirement

What exists and is NOT rebuilt: asset labels with QR and Code 128, sheet and label-printer formats, print and reprint records, ZPL, preview, alignment page (`LabelService.cs`, `LabelsBaseline.cs`, routes `LabelEndpoints.cs:23-38`, screen `/assets/labels`, buttons on the asset list `asset-list.ts:140` and detail `asset-labels.ts:44`); part and bin labels with QR to `/p/<code>` and Code 128 (`InventoryAdmin.cs:245-289`, route `/inventory/labels`, screen `/parts/labels`, entry points on parts list, part detail, store rooms, receiving). Camera decode exists from Run 5 (`scanner.ts`, `scan.ts`) and is not touched.

What is missing (not found by "location" in `Modules.Labels`; the location detail link only prints the ASSETS inside a location, `locations.ts:600`; the locations list has no print action; the onboarding page has no label link):

1. **Location labels (NET-NEW).** `POST /labels/locations/preview` and `/print`: for selected locations (max 500, copies 1 to 20), in an organization format (`ref-ast-label-formats`), HTML or ZPL. Content (spec 5.3): name, path, short code when set, licensee name when the format prints it; QR to `{PublicBaseUrl}/locations/{id}` when the base URL is set (no QR without it); Code 128 of the short code only when the location has one. No print-record table (RB-10, like parts); one audit event `labels.location.printed` (counts and ids, never names).
2. **Locations list entry point (NET-NEW, small).** Row selection and "Print labels" on the locations list, opening `/locations/labels?ids=...` (lazy route, `labels.create` guard) which reuses the label print page family in a location mode.
3. **Onboarding links (NET-NEW, small).** On the onboarding page, a committed locations, assets or parts step shows "Print labels" linking to the existing label pages (`/locations/labels`, `/assets/labels`, `/parts/labels`).

Code 128 only for printing, no camera work. No PDF.

## SME lens notes

AI persona lenses, not experts. Tags: [V] [SME] [INF] [U].
- Gwendolyn Hebert [SME]: rooms, aisles and bins need labels as much as assets; a bin label already prints, the room and area labels do not [INF].
- Anil Raman [SME]: a location QR that opens the location in the app is what a technician scanning a room wants; a name on paper is not an identifier [INF].
- Format choices and the 500 cap are the existing defaults [V].

## Acceptance

### ONB-R7-3-AC1: Red test, location labels print with QR and text
- **Given** three locations (one with short code "BLDG-A", two without), `Labels:PublicBaseUrl` set, and a user with `labels.create` and `locations.view`
- **When** the user previews then prints them on the label-printer QR format as HTML and as ZPL
- **Then** each label carries name, path, the QR to `/locations/{id}` (full URL), the short code where present, ZPL has one block per label times copies, one `labels.location.printed` event exists with 3 ids and no names, and no print record row is written (`R7LocationLabelTests`)

### ONB-R7-3-AC2: Code 128 only where there is a short code
- **Given** the same locations and the Code 128 format
- **When** the user previews
- **Then** the location with a short code gets the barcode, the other two are listed "No short code" (not silently dropped), and the print refuses with 422 `labels_none_selected` when none can print

### ONB-R7-3-AC3: No base URL, no QR
- **Given** `PublicBaseUrl` unset
- **When** a QR format is used
- **Then** the label prints name, path and short code text only, a notice names the missing setting, and no bare id or relative path is encoded

### ONB-R7-3-AC4: Site scope and permission (negative)
- **Given** a Site A user with `labels.create` and `locations.view` on Site A only, and a location of Site B
- **When** the user previews or prints a list containing the Site B location
- **Then** the answer is the same 404 as a missing id, nothing is rendered or audited, and a user with `labels.view` only is refused on print (403)

### ONB-R7-3-AC5: Limits
- **Given** 501 location ids, copies 0 and copies 21
- **When** each is posted
- **Then** 422 with the field message (500 labels, copies 1 to 20), nothing audited

### ONB-R7-3-AC6: Entry points work and siblings are unchanged
- **Given** the locations list, the onboarding page with locations and assets committed, and the Run 5 part label and Run 1 asset label routes
- **When** a user selects two rows and presses Print labels; presses Print labels on the onboarding page; prints an asset and a part label
- **Then** the location mode opens with the two ids, the onboarding links open the three existing pages, and asset and part label output and print records are identical to before (existing `LabelPrintTests`, `R1ScanLabelTests`, `PrtLabel` tests green)

### ONB-R7-3-AC7: Isolation
- **Given** organization A's location ids and a user of organization B
- **When** B previews or prints with A's ids
- **Then** the answer is 404 with no label rendered, the audit catalog lists the new event, and the isolation coverage still names every table (no new table)

## Permissions

Preview: `labels.view` plus `locations.view` at the site. Print: `labels.create` plus `locations.view`. No new verb.

## Blast radius

Labels module (a second service beside the asset one), locations list page, onboarding page, audit catalog (one name), label print page (a mode, not a new page). Risk Low.

## Screens

`scr-ast-location-list` (selection and Print labels), `scr-ast-label-print` (location mode and route `/locations/labels`; novel only as a mode of an existing page), `scr-wiz-onboarding` (links).

## Out of scope here

A print record or reprint tracking for locations (lean for Scott), asset label changes, camera decode, PDF, label designer.

## Open questions

- Add a print record table for locations later (retained)? Lean: only if reprint-tracking is requested.

## Test notes

unit: payload and ZPL text escaping (`^`, `~`, control characters stripped as `Zpl()` does). integration: AC1 to AC5, AC7 with negative control. frontend: location list selection and the mode of the print page. e2e: chain `run7-b1` part 3.

## Resolution (Run 7 Developer)

- Evidence: commit e8d2e3a (backend) and c84c183 (frontend). Run7 R3LocationLabelTests red first then green (copies 1-20, QR only with a public base URL, same 404 outside the caller's sites, no print record); vitest locations and label-print specs; Playwright run7-r3 previews 2 location labels (desktop and 320 px page).
- Disposition: resolved, verified by targeted integration, structural, unit and E2E runs on the developer stack (Gate 4 full regression owed)
