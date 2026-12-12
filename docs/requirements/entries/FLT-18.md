---
id: FLT-18
title: "Schedule completeness check list (vehicles with no scheduled operation or no due date)"
module: "Pack B Fleet (FLT)"
priority: Should
phase: run13
slice: "F4"
round: "R3"
status: Resolved
source: "F4 file row FLT-18 (F4-C); grounding G3 (FLT-18)"
tag: PARTIAL
decisions: ["Run 13 Addendum FL7", "Run 13 Addendum FL1", "Run 13 Addendum FL28", "FLD7"]
owner-overlap: "PMS-01, PMS-22 (core PM engine owns the schedule), RPT-15 and RPT-16 (report catalog and pack report sources), FLT-52 (R4 board reads this source), FLT-12 (vehicle class)"
screens: ["Report viewer (existing report route, one new report definition)"]
components: []
---

# FLT-18 - Schedule completeness check list

## Requirement

**Schedule completeness.** Each fleet-class vehicle in service shows its inspection and maintenance operations with nature and due date (the core PM engine does this). The pack adds a check list: vehicles in service with no scheduled operation, and vehicles with an operation that has no due date. The core PM engine owns the schedule; the pack adds no second schedule. Extension point: PMS-01, PMS-22, RPT-16.

Priority (F4 file): Should (Pack-1)

Source (F4 file): REG [V] 396.3(b)(2); CORE PMS-01, PMS-22

Open question (F4 file): none

## Grounding

Tag: PARTIAL. REUSE: the PM engine already carries nature (PM `kind`) and the due date per vehicle. NET-NEW: a pack-readable "no operation / no due date" list source.

- PM kinds `PmKinds.All = [Maintenance, InspectionPeriodic, InspectionPreuse, Route]`: `Scheduling.Contracts/PmContracts.cs:25-32`; targets asset, asset_class, location: `PmContracts.cs:39`.
- Per asset instance `pm_instance.next_due_local_date` (M047); snapshot `Snapshot(NextDue, LatestAllowed, EffectiveDue, ...)`: `Scheduling/PmProgress.cs:18`.
- Compliance catalog has only `cmp_pm`, `cmp_inspections`, `cmp_clock_breaches`: `Reporting/ComplianceReports.cs:26-41,122-`; no schedule-gap query exists (searched "no pm", "PmCoverage", "pm_coverage" across Reporting, Scheduling, Assets: not found).
- Pack report sources are a code list `PackReportSources.Served = [Permits, PackReviewRegister]`; a report definition naming another source is refused: `Reporting/PackReportingHandlers.cs:~118-130`.
- Data-quality kinds are a CHECK list of ten with none about schedules: `Assets/DataQuality.cs:13-32`.

F4- findings:
- F4-FLT-18a: F4 cites "RPT-16" as the extension point; RPT-16 has no entry file and only the Safety register source (`pack_review_register`) exists. This entry adds the second pack report source.
- F4-FLT-18b: F4 says the PM engine "shows operations with nature"; the PM `kind` is the nature vocabulary of the engine and is NOT the repair / inspection / maintenance list of FLT-19. The list here shows the PM kind; it does not use the FLT-19 nature value.

## Design

- No new table, no second schedule, nothing stored. One additive report source `pack_pm_coverage` registered in `PackReportSources.Served` (Reporting module) over a new compliance query `cmp_pm_coverage` in `ComplianceReports.Queries`. It is a live read of `app.asset`, `app.pm_instance` and the PM target tree (`PmShared.ClassTree`, including the flag target added by FLT-20).
- Row rule (derived at read time): an asset of the class named by the report definition (data: class code `vehicle`, subclasses included) whose status is not retired or disposed gets `no_operation` when it has no active PM instance, and `no_due_date` when it has an active PM instance whose `next_due_local_date` is null. Columns: asset number, class, site, status, finding (`no_operation` | `no_due_date`), PM names with PM kind, earliest due date. In-service means any status not retired or disposed (a held or out-of-service vehicle still needs its schedule because the regulated PM keeps running, PD1).
- Pack data: a `report_definitions` item `fleet.pm_coverage` (title "Schedule completeness", source `pack_pm_coverage`, class filter and citation `396.3(b)(2)` as data, version and effective date per FLT-09). R4 (FLT-52) embeds the same source as a board column.
- Endpoint: the existing report runner, permission `reports.view`, site scope applied; pack off for the site answers 404 (same body as an unknown report). Export through the existing report export (permission `reports.export`), which writes its own audit event before streaming.
- Audit: read-only, no new event. The existing export event is the audit for a downloaded list. Retention: no new record type. RS isolation: org_id (RLS) and site scope on every query, same 404 body.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Marcus Delacroix [SME]: "compliance against what?" The list must say what it counts: a vehicle with no active PM and a vehicle whose PM has no due date are two different findings.
- Terrence Boudreaux [SME]: the schedule must be on the vehicle's file; a truck with no scheduled operation is the gap an auditor finds first [INF].

## Acceptance

### FLT-18-AC1: the check list shows both gaps (source acceptance)
- **Given** organization Alpha, site Depot North (America/Chicago), vehicles TRK-101 (active PMs "Annual inspection" due 2027-05-14 and "Oil and filter" due 2027-02-20), TRK-102 (no active PM) and TRK-103 (an active meter-triggered PM with no estimated next due date)
- **When** Dana Whitfield (`reports.view`) runs "Schedule completeness" on 2027-02-01
- **Then** TRK-102 is listed `no_operation`, TRK-103 is listed `no_due_date`, TRK-101 is not listed, and each row shows asset, class, site, status and the PM kind of its operations

### FLT-18-AC2: scope of the list (retired and non-vehicle assets)
- **Given** TRK-090 with status retired since 2026-12-01 and a pump asset of another class with no PM
- **When** the same report runs
- **Then** neither appears, because retired assets and assets outside the report definition's class are out of scope

### FLT-18-AC3: no second schedule, live read
- **Given** TRK-102 listed `no_operation`
- **When** a planner adds an active PM for TRK-102 with a next due date of 2027-03-15 on 2027-02-02 and the report runs again
- **Then** TRK-102 is no longer listed, no row of any new table was written, and a structural test finds `pack_pm_coverage` reads only the PM and asset tables

### FLT-18-AC4: permission, switch and isolation with negative control
- **Given** Alpha's report, a user with no `reports.view`, a user whose site scope excludes Depot North, the Fleet pack switched off at Depot South, and an administrator of organization Bravo
- **When** each runs or opens the report
- **Then** the first gets 403; the second sees no Depot North rows; the pack-off site and Bravo's call for Alpha's definition id answer 404 with the same body as an unknown report; negative control NC1 (Alpha administrator runs, sees own rows) and NC2 (Alpha export succeeds)

### FLT-18-AC5: export is audited
- **Given** Dana exports the list as CSV
- **When** the export starts
- **Then** the existing export audit row is written before streaming (same transaction as the request row), and the CSV lists the same two findings as the screen

## Deferred

None. The board column that shows the same finding is FLT-52 (R4).
