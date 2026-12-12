---
id: PMS-18
title: "CSV import and export of PMs"
module: "Preventive maintenance (PMS)"
priority: Should
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/grounding_B1.md row PMS-18; grounding_C.md section 3 (exports, rulings); Addendum v1 D6, D22"
parent: "PMS-18 (Module B). Evidence PR03 5.2. Round R4."
decisions: ["Addendum D6", "Addendum D22", "D10"]
owner-overlap: "PMS-01 (protected attributes), PMS-13 approval gate, existing Imports module and wizard, PMS-09"
screens: ["scr-pm-import"]
components: []
---

# PMS-18 - CSV import and export of PMs

## Requirement

Full source text: "CSV import and export of PMs with validation and an error report. Every import has a dry run before it is applied (PR03 5.2). Changes to regulated attributes (PMS-01) go through the PMS-13 approval; imported rows carry the import batch ID and actor type (PR03 7.5)."

Screens: scr-pm-import (upload, dry-run preview, commit). Permission area: scheduling (scheduling.create to import; scheduling.export for the CSV export, held by Auditor and Supervisor, addendum A1; audited as scheduling.export.created).

REUSE: the Imports module and wizard frame (`frontend\src\app\shell\wizard`) and its batch, preview and commit pattern; the server CSV writer that neutralises = + - @ tab CR and is audited (Run 3 ruling); the change proposal gate of D6. NET-NEW: PM row mapping, natural key (external id, or name plus site), and approval routing for protected attributes.

Decision (D22): dry run first, writes nothing; commit is all-or-nothing; assets are referenced by tag and an unknown tag is rejected, never guessed; export round-trips (export then import yields zero changes). A row that touches a protected attribute (regulated flag, hard max, interval of a regulated PM, procedure revision) creates a pending change proposal, not a write (D6). Rows carry the batch id and actor kind `import`. Audit: `scheduling.pmschedule.created/edited` with actor kind import, `scheduling.pmschedule.version_proposed` for protected rows. Exports follow the list filters and site scope and are audited with filter and row count. RS (export).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: a planner loads a few hundred PMs from a spreadsheet and needs line-level errors [INF].
- Walter Fontaine [SME]: a spreadsheet must not become a quiet path to extend a regulated maximum [V PMS-13].
- Priya Nair [SME]: formula injection on export is neutralised by the server writer [V].
- Partial apply is [U]; lean all-or-nothing.

## Acceptance

### PMS-18-AC1: Dry run writes nothing

- **Given** a file with 3 bad rows (unknown tag, bad interval, missing trigger)
- **When** the user runs the dry run
- **Then** the error report lists line numbers and reasons, nothing is written, and the commit button is disabled with the reason

### PMS-18-AC2: Commit carries batch id and actor

- **Given** a clean file
- **When** the user with scheduling.create commits
- **Then** every created row carries the batch id and actor kind import, and re-importing the same file changes nothing

### PMS-18-AC3: Protected attribute becomes a proposal (negative)

- **Given** a row that raises a regulated PM's hard maximum
- **When** the file is committed
- **Then** the hard maximum is not changed, a pending proposal is created, and `scheduling.pmschedule.version_proposed` is audited

### PMS-18-AC4: Round trip and neutralisation

- **Given** an export of the current PMs with a name beginning "=HYPERLINK"
- **When** it is downloaded and re-imported
- **Then** the cell is neutralised in the file, the re-import yields zero changes, and the export is audited with filter and row count

### PMS-18-AC5: Scope and isolation

- **Given** a user with scheduling.create at Site A and a row for a Site B asset
- **When** the dry run executes, and a user from organization B requests the batch id
- **Then** the Site B row is rejected as out of scope, and the batch answers 404 to organization B

## Out of scope here

Import of readings (PMS-20 handles its own CSV); asset import.

## Open questions

- Export permission verb name.

## Test notes

backend: natural key, all-or-nothing, proposal routing. api: 404, export audit.

## Resolution (Run 4)

- Evidence: Run 4 round R4 (R4a backend, R4c gaps, R4b frontend; the R4 commit) on branch feature/20261104-wrenchwell-run4. CSV export (server writer, list filters and site scope, formula neutralisation, audited scheduling.export.created with filter and row count, scheduling.export) and import (dry-run preview writes only the batch row, all-or-nothing commit stamped with the batch id and actor kind import, protected attributes become proposals, round trip zero changes, double commit 409, import_max_rows), scr-pm-import wizard. Tests: PmPartsAndImportTests PMS18_AC1-AC5, PmExportFilterSiblingTests; vitest pm-import; E2E run4-r4 (export download, preview with a bad row, commit).
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).

## Gate 4 hardening (Run 4)

- Evidence: Gate 4 commits 43bcc15 (Compliance/Security fixes, M057) and 5d72177 (self-close review fixes) on branch feature/20261104-wrenchwell-run4. G4-B5 and CR-2: the export writes only the targets at the caller's view sites; the class-target key carries its site; a site-limited round trip replaces only in-scope targets and keeps the rest. G4-B6: the upload limit comes from the rule data file.max_bytes (422). G4-B7: only the previewer may commit a batch (404 otherwise). Tests: Gate4Stream2Tests G4B5_*/B6/B7, Gate4SelfReviewTests CR2_*.
- Disposition: resolved, verified by automated tests (red-first plus sibling, full regression at the Gate 4 head); not yet live-verified in an orchestrator walk (Gate 5).

## Review fix round 1 (Run 4)

- Evidence: Review fix round 1 commits fa29172 and 49833e5 on branch feature/20261104-wrenchwell-run4. F10 (S3): the PM CSV export keeps only rows and targets at the caller's scheduling.export sites (intersected with view). The import round trip compares and replaces only those targets and keeps the rest. Tests: ReviewFix1SitesTests F10_*, Gate4Stream2Tests G4B5_*, Gate4SelfReviewTests CR2_*.
- Disposition: resolved, verified by automated tests (red-first plus sibling, full regression at the round head); not yet live-verified in an orchestrator walk (Gate 5).

## Review fix round 2 (Run 4)

- Evidence: Review fix round 2 commit (see the round 2 STOP IDLE) on branch feature/20261104-wrenchwell-run4. G2 (K176): the import preview and commit compare against the caller's view sites (export narrowing in the export routes only); an import-only user's unchanged round trip changes nothing, and a removed target is removed. Tests: ReviewFix2SitesTests G2_*.
- Disposition: resolved, verified by automated tests (red-first plus sibling, full regression at the round head); not yet live-verified in an orchestrator walk (Gate 5).

## Review fix round 3 (Run 4)

- Evidence: Review fix round 3 commit (see the round 3 STOP IDLE) on branch feature/20261104-wrenchwell-run4. H1 (K181): a caller who exports anywhere compares, replaces and keeps targets against their export sites, so an export-limited user's own file keeps the Site B target live on preview and commit; an import-only caller compares against view (G2). Disclosed edit: ReviewFix1SitesTests F10 round trip restored to its round 1 expectation. Tests: ReviewFix3Tests H1_*, ReviewFix2SitesTests G2_*.
- Disposition: resolved, verified by automated tests (red-first at d38e672 plus siblings, full regression at the round head); not yet live-verified in an orchestrator walk (Gate 5).
