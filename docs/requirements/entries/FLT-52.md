---
id: FLT-52
title: "Fleet compliance board"
module: "Pack B Fleet (FLT)"
priority: Should
phase: run13
slice: "F4"
round: "R4"
status: Resolved
source: "F4 file row FLT-52 (F4-H); grounding G4 (FLT-52)"
tag: PARTIAL
decisions: ["FL1", "FL19", "FL22", "FL26"]
owner-overlap: "RPT-15 (dashboards), RPT-16 (compliance catalog), RPT-19 (role default page), PMS-22, PEN-42 (derived validity), PEN-37 (holds), FLT-18/20 (schedule completeness, bus test), FLT-26/30/40/42/48/49, SAF-70 (tile registry)"
screens: ["Fleet board (report page on the existing report runner, lazy route)", "Dashboard (existing; Fleet tiles)"]
components: []
---

# FLT-52 - Fleet compliance board

## Requirement

**Fleet compliance board.** A page (RPT-15, RPT-19 default for a fleet role) showing per vehicle: annual inspection valid-through and status; defects awaiting certification (holds); bus test due; open official out-of-service orders; roadside certifications due; outside inspection report copy missing; the "housed or maintained" site; vehicles with no scheduled operation (FLT-18); count of late-entry DVIRs this month. A tile with no data shows "not set up". Extension point: RPT-15, RPT-19, RPT-16, PMS-22.

Priority (F4 file): Should (Pack-1)

Source (F4 file): REG [V] 396.3(b); 396.17(c); CORE RPT-15, RPT-16, RPT-19; SME:TB, MD

Open question (F4 file): none

## Grounding

Tag: PARTIAL. REUSE: the tile registry and "not set up" state, role default pages, the report runner, row scopes, derived validity, holds. NET-NEW (additive code): a per-vehicle dataset and report source, one generic tile measure, and pack-declared board columns.

- Role default page and tiles: Reporting/PackDashboardPage.cs:62-77 `PageCodeAsync`, :80-112 `ViewAsync`, :115 `TilesAsync`; a tile is one count; generic measure kinds `report_summary, pack_slot_pending, assets_without_procedure, permits_open_expired, pack_count_by_status, assets_count_by_class_status, pack_valid_through_overdue, qualifications_expiring` (:38-45); an unknown kind yields `NotSetUp` (:128, `DashboardDefinitions.NotSetUp`).
- Per-vehicle rows need a report, and pack reports come from a code whitelist: ComplianceReports.cs:99 `PackProvided` (two entries, constant SQL, :121); `ReportDefinitionsPackHandler` only validates `source` against `PackReportSources.Served = [permits, pack_review_register]` plus datasets (PackReportingHandlers.cs:108-110) and `ApplyAsync` does nothing (:96).
- Datasets (ReportDatasets.cs:71-91: assets, inspections, downtime, qualifications, sds access and others) contain no pack record dataset; a row-scope join exists only for the clock-breach dataset (:339-344). `PackRecordRowScope` exists (Reporting/PackRecordRowScope.cs).
- Reusable unchanged: `cmp_inspections`, `cmp_oos_log`, `cmp_qualifications`, `cmp_clock_breaches`, `cmp_pm` (ComplianceReports.cs:55-82).
- "Housed or maintained site" is not an asset field; `asset.location_id` is the vehicle's location; a dedicated field is a pack asset attribute (`attribute_definitions`).

Findings:
- F4-FLT-52a: RPT-19 default pages exist as `default_page` of role templates; there is no baseline "fleet role" (S22); the default page belongs to the pack's own role template (R1, FL1).
- F4-FLT-52b: the board is a per-vehicle matrix; pack tiles are counts only (S25), so the matrix is a new report source.
- F4-FLT-52c: "count of late-entry DVIRs this month" needs a count of a record field in a month; no generic measure counts a field value.
- F4-FLT-52d: the F4 "page" wording is met by a report page plus tiles; the product shows "valid through" and "held", never "compliant".

## Design

- Dataset `ds_fleet_board` (code, additive in `ReportDatasets`) registered as report source `fleet_board` (added to `PackReportSources.Served`) and offered by the pack manifest `report_definitions` item `fleet_board` (no hard-coded Fleet record type in code: the columns are declared in pack data, see below). One row per vehicle of the vehicle asset class that is not retired or disposed (disposed vehicles are in the FLT-51 list). Row scope: the vehicle's site rights (`reports.view`) plus `PackRecordRowScope` and PEN-32 visibility; a vehicle at an out-of-site location is not a row.
- Columns: `vehicle`, `company_number`, `maintained_site` (the vehicle class attribute `maintained_site` of FLT-12 when set, else the asset's site), `periodic_valid_through` and `periodic_status` (`valid through <date>`, `past valid-through`, `no report`; PEN-42 derived validity over the latest linked set), `holds_awaiting_certification`, `bus_test_due_on` and `bus_test_status` (only when the bus flag is set), `open_out_of_service_orders`, `roadside_certification_due_on` (earliest due of open roadside records), `outside_copy_missing` (flag), `no_scheduled_operation` (flag, the FLT-18 completeness check), `late_dvir_count_month` (site-local calendar month of the vehicle's site, by occurred-at). No column or string says compliant.
- Pack-declared board columns (additive generic mechanism): the report definition lists `board_columns`, each `{ column, kind, record_type, ... }` where `kind` is one of `latest_valid_through`, `count_open`, `count_in_month` (with `where` on a layout field and a `date_field`), `min_due`, `flag`. Code implements these five kinds over `pack_record` and never names a Fleet record type; an unknown kind or record type makes that column "not set up".
- Tiles (manifest `dashboard_tiles`, existing registry): periodic past valid-through (`pack_valid_through_overdue`), open out-of-service orders (`pack_count_by_status`), vehicles with no scheduled operation, holds awaiting certification, bus tests overdue, roadside certifications due, outside copies missing, late-entry DVIRs this month. One additive generic measure `dataset_flag_count` (dataset, column, optional predicate) serves the board-derived tiles. A tile with no data, a source not served, or the pack off shows "not set up" (`DashboardDefinitions.NotSetUp`), never zero.
- Role default page (RPT-19): the pack role template `fleet_manager` (R1) sets `default_page: fleet_board`; baseline roles are unchanged (S22). Reminders for items on the board come from PMS-22 as built.
- Endpoints (existing): report runner `GET /reports/{id}/run` family and export under `reports.view` and `reports.export` at the vehicle's site; dashboard page route as built (`PackDashboardPage`); no new route. Screens: the board is the existing report page with a vehicle link to the vehicle detail; lazy route `fleet/board`; web first. Audit: report reads and exports use the existing report and export events; no new events; the board is read only (no action on a regulated record), so RS items are isolation and export (site rows only).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: one screen the fleet manager opens on Monday; held trucks first, then inspections past their valid-through date, then the missing outside copies.
- Marcus Delacroix [SME]: a vehicle with no scheduled operation should show as a gap, not as zero tasks due; zero hides the problem.

## Acceptance

### FLT-52-AC1: the board shows the per-vehicle items (source acceptance)
- **Given** Alpha at Depot North (America/Chicago) with vehicle 114 (periodic report passed 2027-03-14 under a State program, valid through 2028-03-31; 1 DVIR hold awaiting certification; 0 orders), vehicle 207 (bus flag, last bus test 2027-05-01, 90-day interval; outside inspection with no copy on file; 1 open out-of-service order), and vehicle 311 with no scheduled operation, and fleet manager Gina Broussard with `reports.view` at Depot North
- **When** on 2027-10-04 Gina opens the Fleet board
- **Then** 114 shows "valid through 2028-03-31" and 1 hold; 207 shows bus test due 2027-07-30 (overdue), outside copy missing, 1 open order; 311 is flagged "no scheduled operation"; each row shows its maintained site; no string reads compliant

### FLT-52-AC2: late-entry count is per site-local month
- **Given** vehicle 114 with late-flagged DVIRs occurring 2027-09-30 23:40 (America/Chicago), 2027-10-01 00:10 and 2027-10-03 07:00
- **When** the board is read on 2027-10-04
- **Then** `late_dvir_count_month` for October 2027 is 2 (the 2027-09-30 report counts in September), and the tile "late-entry DVIRs this month" sums the site's vehicles

### FLT-52-AC3: a tile with no data shows "not set up" (source acceptance, negative)
- **Given** an organization with the Fleet pack on, no vehicle asset, and one with the report source name misspelled in a test manifest
- **When** the dashboard page loads
- **Then** the tiles read "Not set up" (not 0), a manifest column of an unknown kind is "not set up" while the others render, and nothing throws

### FLT-52-AC4: periodic status is "valid through" or "past valid-through", never "compliant"
- **Given** vehicle 114 with the report valid through 2028-03-31 and vehicle 400 with a failed component and no follow-up pass
- **When** the board is read on 2028-04-02
- **Then** 114 shows "past valid-through" and 400 shows "no report" (no passing set); a structural test finds no "compliant" or "compliance status" string in the Fleet pack content, the board columns or the tiles

### FLT-52-AC5: isolation with negative controls
- **Given** Alpha's board, an administrator of Bravo and an Alpha user with `reports.view` at Depot South only
- **When** Bravo's administrator runs the report and the Depot South user runs it, and each calls the vehicle detail for vehicle 114
- **Then** neither sees a row for 114 (the run returns only their own scope rows, the detail answers 404); negative control NC1 (Gina sees 114, 207, 311) and NC2 (Gina exports the board, 200)

### FLT-52-AC6: a hold hidden by visibility, and read-only guarantee
- **Given** a visibility rule hiding the defect description of DVIR holds from the Operator role, and a rule or import trying to write a board value
- **When** an Operator reads the dashboard, and the rule and import try to set `periodic_valid_through`
- **Then** the Operator sees the hold count but no defect text; the rule and import are refused (the board is derived data; the underlying pack records answer `denied_regulated` and 403 `regulated_action_person_only`)

## Deferred

The "meter moved, no report" hint is FLT-53 (Could, deferred by FL29). The practitioner view of which items belong on the board is an owed check.
