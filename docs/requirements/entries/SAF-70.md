---
id: SAF-70
title: "Safety and compliance dashboard page"
module: "Pack A Safety (SAF, Module F1)"
priority: "Should (Pack-1)"
phase: run12
slice: "F1"
round: "R6"
status: Resolved
source: "Business_Requirements\\cmms-business-requirements-F1-safety-pack.md row SAF-70; core RPT-19, RPT-20, DR3; RPT-16 (umbrella, no entry file)"
tag: PARTIAL
decisions: ["Run 12 Addendum S1", "Run 12 Addendum S22", "Run 12 Addendum S25", "Run 12 Addendum S26", "Run 12 Addendum S30"]
owner-overlap: "RPT-19 role default pages, RPT-20 leadership page, SAF-11 incident log, SAF-33 lockout inspection report (R3), SAF-44 open lockouts (R5), SAF-47 permit register (R2), SAF-57 to 61 trucks and cranes (R4), PEN-42 derived validity"
screens: ["Safety and compliance dashboard page"]
components: []
---

# SAF-70 - Safety and compliance dashboard page

## Requirement

Full source row text (verbatim):

| SAF-70 | **Safety and compliance dashboard page.** Default tiles for the safety coordinator: procedures overdue or due within the early-warning window; procedures with no procedure or open deviations; open and expired permits; open lockouts (Pack-2); trucks and cranes out of service; overdue crane certifications; certifications and training expiring; open incidents. A tile with no data source shows "not set up". Extension point: RPT-19. | Should (Pack-1) | CORE RPT-19, RPT-20, DR3; SME:WF, RD | none |

## Grounding

Tag: PARTIAL (G5). REUSE: dashboards, tiles of kinds kpi, report, list, note, and the "Not set up" state for a KPI with no compute key. NET-NEW: pack tile sources (a generic registry read from the manifest, S25), the Safety Coordinator role default page, the report definitions.

Evidence (G5 and G4; paths relative to C:\REPOS\Wrenchwell_run12):
- Tile kinds `kpi | report | list | note` with exactly one reference (`ck_tile_ref_matches_kind`, `backend/src/Wrenchwell.Data/Migrations/Sql/M071_*.sql:28-33`); a KPI definition with no compute key shows `NotSetUp` (`DashboardService.cs:518-521`, `DashboardDefinitions.NotSetUp = "Not set up"` `:31`).
- Tile sources are code: live lists `DashboardDefinitions.Lists` (10 entries, `DashboardService.cs:38-51`) and `KpiComputeRegistry` (`KpiComputeRegistry.cs:300-318`, 51 registered, 13 deferred); not found by `pack` in `KpiComputeRegistry.cs`, `ReportDatasets.cs`, `DashboardService.cs`.
- Role defaults are code (`RoleDefaults`, `DashboardService.cs:60-67`), six baseline roles, no Safety role (`TenancyContracts.cs:126-136`); the fixed leader page has one safety tile `safety_flagged_open` (`DashboardService.cs:75-79`).
- Report catalog is a static list (`ComplianceReports.cs:46-84`); RW-CM-06 permit log is a placeholder "Safety pack, which is not built" (`ReportCatalog.cs:181-182`); no RPT-16 entry file exists.
- RPT-15 inner-joins `app.work_order` so a non-work-order clock never appears (`ComplianceReports.cs:140`; S11 changes it to a left join, R3).
- Data for the tiles exists as rows: derived valid-through (`M100:80`), permits (`work_order_permit`, M038), holds (`M099:406`), certifications (`M095:286`), qualifications expiring (`cmp.certificates_expiring`), asset status, pack records by type and status.

SAF findings (G5 SAF-70 section 4, G4 SAF-33 section 4):
- SAF-70a: "Default tiles for the safety coordinator": no such role and no pack default page exist; RPT-19 maps safety and compliance to the Auditor default. Resolved: the Safety Coordinator role template (S22) carries the default page.
- SAF-70b: "A tile with no data source shows not set up": true only for a KPI without a compute key; a list tile with an unknown code is not a state. Resolved: the registry treats any tile whose source is missing, unregistered or switched off as "Not set up".
- SAF-70c: "replaces the stopgap in DR3" (SAF-11) needs the same code change; resolved in Design.
- SAF-70d (G4 SAF-33a): RPT-16 is an umbrella row with no mechanism; the report definitions come from the manifest key `report_definitions` (S25).
- SAF-70e (writer): incident counts are hidden from users who cannot view the type (SAF-65); leaders keep the stopgap tile (open question, spec section 10).

## Design

- Manifest key `dashboard_tiles` (S25), read by `DashboardService` through `IPackTileRegistry` for packs that are switched on (no new table; the registry is rebuilt from `platform.pack_content_version.content` of the content version in force). Each tile: `code`, `title`, `source` {`kind` kpi or report or list, `key`, `params`}, `link`, `required_verb`, `replaces` (optional, the stopgap code). Registration audits `reporting.dashboardtile.registered` (new, a platform job record row, once per content version).
- Generic KPIs added to `KpiComputeRegistry` (pack-agnostic, parameters are data): `pack.count_by_status` (record type, statuses), `pack.valid_through_due` (record type or derived validity code, window days), `pack.review_due` (review task template code, window days), `assets.count_by_class_status` (asset class, status). All honour the site scope and `IRecordVisibility`.
- Eight default tiles (F1 text; each tile may carry two numbers):
  1. `procedures_inspection_due`: `pack.review_due` over the procedure inspection review task template (R3), overdue and inside the early-warning window.
  2. `procedures_gaps`: assets flagged lockout required with no procedure (report over flags, links, exception records, S7) plus open deviations (R3).
  3. `permits_open_expired`: open and expired permits from the permit register (R2).
  4. `open_lockouts`: `pack.count_by_status` over `lockout_record` statuses open (R5, Pack-2).
  5. `trucks_cranes_out_of_service`: `assets.count_by_class_status` over the truck and crane classes, status out of service.
  6. `crane_certifications_overdue`: `pack.valid_through_due` over the crane monthly certification (R4).
  7. `certs_training_expiring`: existing KPIs `cmp.certificates_expiring` and the qualification expiring source.
  8. `incidents_open`: `pack.count_by_status` over `safety_incident` statuses open and investigating; `replaces` `safety_flagged_open` for users who can view the type.
- "Not set up": a tile whose record type, KPI or report is not registered, whose pack is off, or whose source row is absent shows "Not set up" (never zero). A tile the user has no verb for is not shown.
- Role page: manifest key `role_templates` (R1) gives the Safety Coordinator template a default page `safety_compliance`; `RoleDefaults` consults the template before the baseline map. Baseline roles are unchanged (S22); users without the template see their usual page.
- Reports: manifest key `report_definitions` registers `rpt16_lockout_inspection_certificates` (dataset `pack_records`, record type `lockout_inspection`, columns from the layout, last and next from status and signed date) and `permit_register` (dataset over `work_order_permit`, replacing the RW-CM-06 placeholder text in R2); each audits `reporting.reportdefinition.registered` (new). Run and export through the report runner (`reports.view`, `reports.export`).
- Endpoints: the existing dashboard page read route (verb as RPT-19) and the report runner; no new route.
- Screens: the Safety and compliance dashboard page (existing dashboard component, tiles from the registry).
- RS: roles (template page), isolation (site scope, visibility), audit.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.

- Raymond Guidry [SME]: the leader wants one number per site; "Not set up" must never look like zero.
- Walter Fontaine [SME]: the page counts records and reminders; it never says a site is compliant.

## Acceptance

### SAF-70-AC1: The coordinator sees the eight default tiles

- **Given** Alpha with the Safety pack on from 2027-01-04, Dana Ortiz holding the Safety Coordinator template at Plant 1, records for every source (3 procedures overdue, 2 assets lockout required with no procedure, 4 open permits, 1 expired permit, 2 open lockouts, 1 truck out of service, 1 crane certification overdue as of 2027-06-30, 5 certifications expiring, 1 open incident)
- **When** Dana opens her home page on 2027-06-30
- **Then** she lands on the page `safety_compliance` with eight tiles showing, in order, 3; 2; 4 open and 1 expired; 2; 1; 1; 5; 1, each linking to its list

### SAF-70-AC2: A tile with no data source shows "Not set up" (negative)

- **Given** organization Charlie with the pack on but no crane record type registered and no lockout records module
- **When** its coordinator opens the page
- **Then** tiles 4 and 6 show "Not set up", not 0; tile 5 shows its truck number only; a tile for which the user lacks the verb is not shown

### SAF-70-AC3: Incident tile and the stopgap

- **Given** INC-0007 (open), Dana (can view incidents) and Operations Leader Ray Pruitt (cannot)
- **When** each opens the leadership page
- **Then** Dana sees "Open incidents 1" replacing the stopgap; Ray sees the stopgap "Safety concerns open" and no incident count; neither sees the old title "Safety pack incident log not set up" once the type is registered

### SAF-70-AC4: Role default page does not change baseline roles

- **Given** Planner Pat Kim with no template and Dana
- **When** each opens the home page
- **Then** Pat sees the Planner default page unchanged; only Dana lands on `safety_compliance`; removing the template from Dana returns her to the baseline page

### SAF-70-AC5: Tenant isolation with negative control

- **Given** the tile data of Alpha and an Administrator of Bravo with the pack on and no records
- **When** Bravo opens the page and calls `GET /pack-records/{id}` with an Alpha record id taken from an Alpha tile link
- **Then** Bravo's counts are Bravo's only (each source shows "Not set up" or 0 from its own rows), the Alpha links answer 404; NC1 Dana's tile counts equal the Alpha rows and NC2 Dana follows a tile link (200)

### SAF-70-AC6: Registration is audited and report definitions run

- **Given** content version 1 of the Safety pack switched on for Alpha on 2027-01-04, and a forced audit failure case
- **When** the materializer registers the tiles and report definitions, and Rae runs `rpt16_lockout_inspection_certificates` on 2027-06-30
- **Then** `reporting.dashboardtile.registered` and `reporting.reportdefinition.registered` rows exist once (a second switch-on writes none), the report lists each certificate with machine, date and signer and exports; in the failing case nothing is registered

## Out of scope here

Aggregate incident counts for leaders without the view (open question); the data sources owned by R2 to R5 (this entry registers tiles over them and shows "Not set up" where a source does not exist yet).

## Resolution (Run 12 R6)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters G ff1d466d and H 2f960be2 before R6 (red tests f7bfa927, 53b96ac7); red tests by the QA Engineer subagent before the code 3573b52b; code e7ace2fc (part A: PPE, SDS, retention, no automation; M129), a81330a4 (part B: incidents, privacy, investigation, field report, audit packet, dashboard; M130), 5499232c (screens); E2E 00c56d10; R6b defect fixes red-first 7fe9dc47 then 95feecb3.
- Suites: whole INT/Run12 954/954 at the part B head, then R6ScreenReads 4/4, R6bFix 15/15, Run12.R6* 130/130, siblings 182 + 122 + 240 + 96; unit 2701/2701; structural sweep green (1904 in 16 shards at the R6b head, Run12RoundR6Tests 57/57); frontend 2321 + amended fixtures green; E2E run12-r6 3/3 + slowmo with 0 unexpected failed requests, rerun after R6b with no workarounds green, regressions run12-r1..r5, run3-r4b, route sweep green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
- Eleven tiles (F541, F917), "Not set up" judged before the verb (F994); the Safety Coordinator template gains reports.view only (F1004, RS roles); RPT-16 Machine column.
