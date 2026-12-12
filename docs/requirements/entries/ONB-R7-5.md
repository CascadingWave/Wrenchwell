---
id: ONB-R7-5
title: "Import wizard finish: interactive column mapping (dry run and error report already exist)"
module: "Platform (H) - Import"
priority: Should
phase: run7
slice: S6
status: Resolved
source: "Business_Requirements PLT-54 ('an import wizard with column mapping, dry run and error report'); Run 6 Gate 5 report s.5 (PLT-54: browser-side header mapping); Addendum A10; grounding_B.md ONB-R7-5; code Modules.Imports/ImportService.cs:76-135, :183-185, :728-735, :744, ImportPlan.cs:26-27, frontend features/imports/import-wizard.ts, core/strings/imports.ts:54, features/reports/header-map.ts"
parent: "PLT-54 and PLT-31 (Run 6 partial). Round R3 (onboarding). SHRUNK after grounding (dry run and error report are done)."
decisions: ["RB-13", "A10", "RB-8"]
owner-overlap: "PLT-31 framework (Runs 2 to 6), ONB-R7-1 (users template uses the map), ONB-R7-7 (error body)"
screens: ["scr-ast-import-wizard", "scr-ast-import-detail"]
components: ["ImportPlan.ApplyMap (new)", "UploadImport.ColumnMap (new field)", "import_batch.column_map (M075)", "ImportService upload, run, redaction, error file (REUSE, call the one function)", "import-wizard.ts step 2 (REUSE, new state)", "header-map.ts (REUSE the pure function)"]
---

# ONB-R7-5 - Interactive column mapping

## Requirement

Grounded state. Done in Runs 2 to 6 for every framework kind (twelve): staging, dry run with row outcomes, error file with the failed rows plus `row_number` and `error`, commit all-or-nothing or skip bad rows, undo, drafts; header aliases per template (`ImportPlan.cs:26-27`). NOT built: choosing which file column feeds which template column. The wizard says so itself (`strings/imports.ts:54` "Column mapping is not in this release; headers must match the template."); Run 6 added only a browser-side header comparison inside the onboarding page (`reports/header-map.ts`), nothing uploaded or stored (A10, PARTIAL). So this entry is the one missing piece.

**Design (RB-13).** Step 2 of the existing five-step wizard gains a mapping state. After the file is chosen the browser reads only the header row (existing `mapHeaders` function, extended with auto-suggest by alias or case-insensitive name). When every required column is present by name or alias and nothing is unknown, the state is "Not needed" and nothing changes for the person. Otherwise a mapping table lists each file header with a select of the template's columns plus "Ignore this column"; Upload is disabled until each required column is covered. The upload carries `columnMap` (`{source header: template column}`, at most 100 pairs). The server stores the ORIGINAL file unchanged, saves the map on the batch (`import_batch.column_map jsonb null`, M075), and applies it in ONE function `ImportPlan.ApplyMap(header, map)` called by upload, dry run, commit, `Redacted` and `ErrorFile`, because the run re-reads the stored file and recomputes the header (`ImportService.cs:183-185`). Audit: `import_batch.uploaded` payload gains `column_map` as header-name pairs (never cell values) and one `imports.batch.mapped` event.

**Hazard to close (found on disk).** `Redacted` masks by exact header name (`ImportService.cs:728-735`); a mapped column that the template redacts (vendor tax id) must still be masked, in staged rows and in the error file (red test AC3).

REUSE: all of the above plus `ImportPlan.CheckHeader`, the wizard frame and step states. NET-NEW (not found by column map, mapping in `Modules.Imports` and the wizard): `ApplyMap`, `column_map`, the table state, the detail-page "Columns mapped" list.

## SME lens notes

AI persona lenses, not experts. Tags: [V] [SME] [INF] [U].
- Marcus Delacroix [SME]: licensees arrive with their own spreadsheets and headers; renaming columns in Excel first is where week one is lost [INF].
- Priya Nair [SME]: keep the file as received; the evidence is the original plus the mapping [INF].
- Walter Fontaine [SME]: a mapping that bypasses a masked column is a data leak by renaming [INF].

## Acceptance

### ONB-R7-5-AC1: Red test, a differently named file imports with a map
- **Given** a locations file with headers "Site Name", "Code", "Parent", "Notes" and the locations template columns (`external_key`, `name`, `parent`, ...)
- **When** the person maps Site Name to `name`, Code to `external_key`, Parent to `parent`, ignores Notes, uploads, runs the dry run and commits
- **Then** the stored source file is byte-identical to the file chosen (hash equal), `column_map` holds the three pairs, the dry run and commit use it (the same rows and outcomes as the same file with the template's own headers), the warning "Unknown column Notes is ignored" is not shown because it was mapped to Ignore, and one `imports.batch.mapped` event exists (`R7ColumnMapTests`)

### ONB-R7-5-AC2: Not needed when headers already fit
- **Given** a file with the template's own headers or aliases
- **When** the person chooses it
- **Then** the mapping state is not shown, upload sends no `columnMap`, `column_map` is null and behaviour is byte-identical to Run 6 (existing import tests stay green)

### ONB-R7-5-AC3: A mapped redacted column stays masked (negative)
- **Given** a vendors file whose tax id column is headed "TaxID" and mapped to `tax_id`
- **When** the batch is staged and the rows and the error file are read
- **Then** every non-empty tax id shows `(hidden)` in staged rows and in the error file, exactly as with the template header, and the source-file endpoint's existing rules are unchanged

### ONB-R7-5-AC4: Invalid maps are refused (negative)
- **Given** a map with two sources to one target, a target that is not a template column, 101 pairs, and a map leaving a required column uncovered
- **When** each is posted
- **Then** each answers 422 `column_map_invalid` naming the problem in plain words, nothing is stored, and the wizard disables Upload with the same reason in text before the call

### ONB-R7-5-AC5: Re-run uses the stored map
- **Given** a mapped draft batch, a second dry run after the person returns next day, and a commit
- **When** each runs
- **Then** every run re-applies the stored map (no header error on re-read), results are identical, and a tamper attempt that changes `column_map` after upload is impossible through any route (no endpoint writes it; a structural test names the single writer)

### ONB-R7-5-AC6: Error file keeps the person's own headers
- **Given** a mapped batch with two bad rows
- **When** the error file is downloaded
- **Then** it holds the original headers in the original order plus `row_number` and `error`, every cell neutralised, so fixing and re-uploading needs the same map and the wizard offers "Use the same mapping" when the headers match a map used before in this session

### ONB-R7-5-AC7: Isolation and all kinds
- **Given** organization B and every framework kind including `users` (ONB-R7-1)
- **When** B reads A's batch detail and a mapped upload is made for each kind
- **Then** B gets 404 and sees no `column_map`, the mapping works for all kinds through the same function, and the PM schedule import is unchanged (it has its own lenient header, ONB-R7-7)

## Permissions

None new. Upload keeps the template permission. Reading `column_map` follows batch visibility.

## Blast radius

`ImportService` upload and run (one new call), `Redacted`, `ErrorFile`, `UploadImport` record (additive field), M075 column, wizard step 2, detail page. Existing batches unaffected (null map). Risk Medium (the redaction path).

## Screens

`scr-ast-import-wizard` (mapping state; flagged at Gate 2 as the one novel element: a table of `ww-select` rows in the existing card, auto-suggested, one column at 320 px), `scr-ast-import-detail` (read-only "Columns mapped" list).

## Out of scope here

AI mapping (AIF-11, 1.1), saved mapping templates, mapping for the PM schedule import, value transformation (date formats, units), re-ordering columns.

## Open questions

- Remember a mapping across sessions by header signature (lean: later, needs a table).

## Test notes

unit: `ApplyMap` (alias then map, duplicates, case, empty). structural: one writer of `column_map`, lock hash for M075. integration: AC1 to AC7 with a failing negative control for B. frontend: mapping table states, Upload disabled reasons. e2e: chain `run7-b1` part 5 (differently named locations file).

## Resolution (Run 7 Developer)

- Evidence: commit e8d2e3a (backend) and c84c183 (frontend). Run7 R3ColumnMapTests and unit R3ColumnMapUnitTests red first then green (original bytes kept, map stored once and audited as header pairs, applied before redaction); vitest wizard spec; Playwright run7-r3 mapping step; templates list sends the aliases the server accepts. AC6 'use the same mapping' (a should) not built: carried.
- Disposition: resolved, verified by targeted integration, structural, unit and E2E runs on the developer stack (Gate 4 full regression owed)
