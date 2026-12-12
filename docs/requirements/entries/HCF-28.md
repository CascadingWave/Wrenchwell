---
id: HCF-28
title: "Impairment board and history with filters and export"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Should
phase: run13b
slice: "F6"
round: "R2"
status: Resolved
source: "F6 file row HCF-28 (H-C); grounding G3 (HCF-28); Addendum HR14"
tag: PARTIAL
decisions: ["HR14", "HR25", "PLT-31"]
owner-overlap: "HCF-25 (elapsed at read), HCF-22 (no response filter), HCF-52 (Could, reuses the tiles), HCF-40 (R4 packet), HCF-41 (R4: auditor accounts have no export)"
screens: ["healthcare/impairments/board", "healthcare/impairments/history", "dashboard tiles"]
components: ["IPackRowSource pack_hcf_impairment_board", "IPackRowSource pack_hcf_impairment_history", "one shared row builder", "dashboard_tiles healthcare.open_impairments and healthcare.over_limit", "report_definitions healthcare.impairment_board and healthcare.impairment_history", "export service (PLT-31)", "GET /healthcare/impairments/board and /history"]
---

# HCF-28 - Impairment board and history

## Requirement

**Impairment board and history.** A board lists open impairments with elapsed time and flag state, and a history lists closed ones with duration, response and sign-off. Filters: site, building, system, date range, "over limit", "no response recorded". Export through the export service (PLT-31). The asset timeline shows impairments for the system (AST-25). Priority: Should (Pack-1). Source: RPT-23, PLT-31, AST-25. Open question: none.

## Grounding

Tag: PARTIAL. REUSE report definitions, tiles and the export service; NET-NEW row source classes.

- Report definitions and tiles are manifest handlers (`Reporting/PackReportingHandlers.cs:55-75`). Sources are code: `IPackRowSource {Source, Columns, Permission, RowsAsync(sites)}` (`Reporting.Contracts/PackRowSources.cs:11-25`), registered like `Hosting/RefrigerantRegistration.cs:67-68`; models `Refrigerant/ExceedanceReads.cs:258-292` (register) and `:294-` (clock board).
- The runner builds the definition from the source columns (`Reporting/PackSourceReports.cs:44-48`); a pack source runs only while its pack is on (`:14-21`). A column filter spec exists (`Reporting.Contracts/ReportingR3CatalogContracts.cs:29`).
- Column kinds are text, number, date, bool; there is no datetime kind (instants go as text, elapsed as number).
- Not verified: whether the runner applies filters on a pack source for date and bool columns (G3 could not find it). Build verifies first; fallback is to filter in the source and log it (HR14).
- The asset timeline for pack records (`Assets/RecordTimeline.cs`) was not read for this row.

## Design

- Sources `pack_hcf_impairment_board` (status `open` or `restored`) and `pack_hcf_impairment_history` (status `closed`), one row builder. Columns: `number`, `site`, `building` (location path), `system`, `start_at` (text), `elapsed_minutes` (number, read-time), `status`, `over_limit` (bool), `internal_limit_passed` (bool), `response` (text), `no_response_recorded` (bool), `restored_at`, `closed_at`, `signed_by`, `late` (bool), `delivery_state`. `over_limit` and elapsed are computed at read from instants (HCF-25), never from the stored status.
- Permission `healthcare.view`; the row source receives the caller's visible site set; a site the caller cannot see contributes no rows and no count.
- Filters through the report filter spec on the columns (site, building, system, `start_at` range, `over_limit`, `no_response_recorded`); the façade routes `GET /healthcare/impairments/board` and `/history` accept the same filters.
- Tiles `healthcare.open_impairments` and `healthcare.over_limit` carry their formula text; no "compliant" text; no score.
- Export through the existing export service (sanitized, logged; PLT-31); a large history runs in the background with progress. A read-only auditor account (R4, HR25) has NO export.
- Asset timeline entry for impairments of the system is a link from the asset's timeline to the board filtered by system (no change to the timeline engine if it cannot read pack records; verify).

## SME lens notes

AI persona lenses, not experts. Life-safety lens: the board is the first thing a life-safety officer opens at shift change; the flag "over limit" must be read from instants [SME]. Records lens: an export leaves the system and must be sanitized and logged [SME, PN]. Open to confirm: which filters a surveyor asks for.

## Acceptance

### HCF-28-AC1: board lists open records with elapsed and flag
- **Given** three records at North Campus: A started 2027-06-15 08:00 open, B open and over the limit, C closed with signature; the board read at 2027-06-15 19:00
- **When** Ravi Menon opens the board
- **Then** A and B appear (not C), A shows elapsed 660 minutes and over_limit true (it is past 10 hours), B shows its own values, each shows "response" or "no response recorded", and C appears in the history with duration, response and `signed_by`

### HCF-28-AC2: filters narrow the list
- **Given** 12 records across North Campus and South Campus, buildings East Wing and Tower, systems SP-E3 and SP-T1
- **When** Ravi filters site North Campus, building East Wing, system SP-E3, date range 2027-06-01 to 2027-06-30, over limit true, no response recorded true
- **Then** only the records that satisfy all conditions are listed, the count matches an independent query, and an invalid date range is refused 422

### HCF-28-AC3: export is logged and sanitized
- **Given** Ravi has `healthcare.export` and a Read-only auditor has `healthcare.view` only
- **When** Ravi exports the history of the last 365 days, and the auditor tries the export
- **Then** Ravi receives the export through the export service with an audit row naming him, the file carries no cell starting with a formula character, and the auditor is refused 403

### HCF-28-AC4: pack off and sites the caller cannot see (negative)
- **Given** the pack switched off at South Campus, and Ravi scoped to North Campus only
- **When** he reads the board and requests the South Campus rows by filter
- **Then** no South Campus rows and no counts appear (the same shape as an unknown site), and the report run for a site with the pack off answers 404 as an unknown report

### HCF-28-AC5: cross-org isolation with a control
- **Given** Bravo's impairments and Nadia Cole
- **When** Nadia opens Alpha's board route and the Alpha source report
- **Then** she receives 404 for Alpha ids and only her own organization's rows on her own board; control: Ravi (Alpha) sees Alpha rows only

## Build notes (Run 13b R2)

Resolved in round R2 (commits 95521796 red-first tests, 8bdbb7ac code, and the R2 close commit with the QA-R2 defect fixes D1 to D7 and M260); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR2*Tests.cs, Tests.Structural/Run13bRoundR2Tests.cs and Tests.Unit ImpairmentElapsedMathTests. Forks F1525 to F1548 in the run status file.
