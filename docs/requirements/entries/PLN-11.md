---
id: PLN-11
title: "Printable and exportable schedules (print view and CSV)"
module: "Planning (PLN)"
priority: Should
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/s3_rows.md row PLN-11; W/grounding_B2.md section 1 PLN-11; Module B PLN-11; Roadmap (PDF deferred)"
parent: "PLN-11 (Module B). Round R6."
decisions: ["Addendum D15", "Addendum D24", "Addendum D27"]
owner-overlap: "PLN-01 (board filters), PLN-05 (backlog filters), PLT-22 (export audit)"
screens: ["scr-pln-print"]
components: []
---

# PLN-11 - Printable and exportable schedules (print view and CSV)

## Requirement

Full source text: "Printable and exportable schedules (PDF, CSV)". There is no PDF engine in this build: the deliverable is a print-ready view plus CSV, and a true PDF waits for an approved library (open for Owner, RS).

Screen: scr-pln-print. Permission area: scheduling.view to see, scheduling.export for CSV (Auditor and Supervisor, addendum A1, RS).

REUSE: the server CSV writer with formula neutralisation (= + - @ tab CR), filters and site scope, export audit pattern from Run 3 [V grounding_C section 3 rulings; RR D19]. NET-NEW: the schedule print stylesheet view and the schedule CSV query.

Decision: the CSV follows the board or backlog filters and the caller's site scope, carries local time, the site zone label and a UTC column, and has no cost columns without the cost permission. Large exports stream. Each export is audited with scope, filters and row count (event `scheduling.export.created`, addendum A2). No outside calls and no paid service (D27).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: a printed week on the wall is still how many crews work [SME].
- Edge cases [INF]: a title beginning with `=HYPERLINK` is neutralised; an empty filter prints "no rows" and still audits; the print view hides controls; times never printed without the zone.

## Acceptance

### PLN-11-AC1: Filtered CSV

- **Given** a filtered week on the board
- **When** the user exports CSV
- **Then** the file holds only the visible rows, includes site zone and UTC columns, and an export audit row records filter and row count

### PLN-11-AC2: Formula injection neutralised

- **Given** an order titled "=HYPERLINK(...)"
- **When** it is exported
- **Then** the cell is neutralised so it cannot execute in a spreadsheet

### PLN-11-AC3: Permission refusal (negative)

- **Given** a user without the export permission
- **When** they press Export or call the endpoint
- **Then** the button is disabled with a reason and the API answers 403

### PLN-11-AC4: Site scope and isolation

- **Given** a user limited to Site A, and organization B
- **When** each exports, or a B user requests an A export
- **Then** the Site A user's file has no Site B rows, and the B request answers 404

### PLN-11-AC5: Print view

- **Given** a week on the board
- **When** the user opens the print view
- **Then** a clean page prints with zone-labelled times and no controls

## Out of scope here

True PDF generation; cost columns for users without the cost permission.

## Open questions

- PDF library approval: Owner.

## Test notes

backend: writer neutralisation and scope. api: 403/404. e2e: print view renders.

## Resolution (Run 4)

- Evidence: Run 4 round R6b (backend, frontend; the R6b commit) on branch feature/20261104-wrenchwell-run4. Print view (scr-pln-print, print stylesheet, no PDF engine) and CSV from the server writer: only visible rows, local time + zone + UTC columns, no cost columns without view_costs, formula neutralisation, csv_max_rows cap with a notice header, scheduling.export required (Planner 403) and audited scheduling.export.created with filters and row count; site scope and isolation. Tests: MyDayPrintTests (PLN11_*); vitest pln-r6b; E2E run4-r6b.
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).
