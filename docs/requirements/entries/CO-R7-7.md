---
id: CO-R7-7
title: "Report and export disclosure: inventory export cost every-site rule (CSE-R6-45), PM packet cycles and packet rights rechecked (CSE-R6-41/42), legal-holds report all-sites check (S1), shared dashboard tile name site check (S2) (carry-over)"
module: "Reporting (record packets, compliance reports, dashboards); Inventory (exports)"
priority: Must
phase: run7
slice: S6
status: Resolved
source: "Runs/Run6/Gate5_Report_Run6.md s1.0-10 (S1, S2), s2 (CSE-R6-41, 42, 45); Runs/Run6/work/dev_status.md 'Not fixed'; Runs/Run7/work/carryover_candidates.md A2 (CSE-R6-45, 41/42), A3 (S1, S2); code Inventory/InventoryAccess.cs:49-50; Inventory/InventoryExports.cs:27, :67, :101; Reporting/RecordPacketService.cs:45-50, :56-67, :126-138, :159-172, :309-336, :338-349; Reporting/ComplianceReports.cs:79-82; Reporting/ReportDatasets.cs:437-441; Reporting/ReportBuilder.cs:165; Reporting/DashboardService.cs:565-592; Reporting/ReportAccess.cs:36-75"
parent: "Run 6 Gate 5 carry-overs CSE-R6-45 (Tier-1 candidate), CSE-R6-41/42, S1, S2. Round R1 (tenant-scope-adjacent)."
decisions: ["Addendum D14", "K330", "RS1 (legal holds need the source at every site)", "RS (roles, export)", "Run 6 C-07 (cost needs view_costs at the site)"]
owner-overlap: "INV-xx exports (parts, stock, ledger), RPT-17 (record packets), RPT-15 (compliance reports), RPT-19/RPT-22 (dashboards, sharing), CO-R7-13 (CSE-R6-31 canRequestPacket, CSE-R6-48), CO-R7-11 (packet CSV, held-file filter)"
screens: ["Inventory exports", "Audit packet request (work order, asset, PM schedule)", "Compliance reports", "Dashboards"]
components: ["InventoryAccess.CanSeeCostsAsync", "InventoryAccess.CanSeeCostsAtEverySiteAsync (new)", "InventoryExports.PartsAsync/StockAsync/LedgerAsync", "RecordPacketService.PmPartsAsync / RunAsync / DownloadAsync", "RecordPacketService.RequestRightsAsync (new, one rule)", "ComplianceReports.LegalHolds definition", "DashboardService.ReportTileAsync"]
---

# CO-R7-7 - Report and export disclosure

## Requirement

Five small disclosure gaps, all re-read on main aa4bbb2 (2026-11-11) and all still present. None adds a new table or verb. Each is closed by a red-first test and a sibling-path test; no existing check is removed.

### CSE-R6-45 - inventory export cost is gated on view_costs at ANY site (OPEN, Low, Tier-1 candidate)

- `Inventory/InventoryAccess.cs:50` `CanSeeCostsAsync = HasAsync(Areas.WorkOrders, Actions.ViewCosts, ct)`; `HasAsync` (`:42-46`) is `a.Has(area, action)`, i.e. the permission at ANY site. It is used by the three CSV exports at `Inventory/InventoryExports.cs:27` (parts), `:67` (stock by bin) and `:101` (ledger) to add cost columns (average and last receipt unit cost, value). A person with `work_orders.view_costs` at site 1 and `inventory.export` at sites 1 and 2 therefore exports costs of site 2's stock. The report engine already has the stricter rule: `ReportAccess.ScopeAsync` computes `cost = CoversAsync(a, [(WorkOrders, ViewCosts)], sites, ct)` over every site of the scope (`ReportAccess.cs:61`, "the stricter per-site rule", `:67-75`).
- Fix, local to the exports: new `InventoryAccess.CanSeeCostsAtEverySiteAsync(IReadOnlySet<Guid>? exportSites, ct)`: true for a system actor; otherwise the caller's `work_orders.view_costs` grant must cover EVERY site in `exportSites` (null = every site: the grant must be `AllSites`). The three exports pass the export-site set they already compute (`ImportLookups.UsableSitesAsync(access, Actions.Export, ct)`, `:25`, `:65`, `:99`). Cost columns are included only when that is true; otherwise the cost-free layout is exported (as today for a person with no view_costs) and the audit payload `costs` field (`InventoryExports.cs:50`, `:88`) records the decision. The on-screen reads (`PartService.cs:83`, `:505`, `StockService.cs:103`, `CountService.cs:124`, `TransferService.cs:484`, `StockLedger.cs:217`) keep `CanSeeCostsAsync`; they are per-row at the site and are NOT changed (Out of scope; Open questions).
- Ruling (RS): the every-site rule for export cost columns; a mixed-site person gets the file without cost columns and is not refused (no new error). Recorded in `rulings_A_part1.md`.

### CSE-R6-41 - PM packet includes cycles of sites the requester cannot view (OPEN, Low)

- `RecordPacketService.PmPartsAsync` (`:309-336`): `sites = PmSitesAsync(pmId)` (the instance sites of the schedule); `costs` is the every-site test (`:312`); the packet's cycles come from `SELECT (to_jsonb(t) || jsonb_build_object('work_order_number', w.number)) FROM app.pm_cycle t LEFT JOIN app.work_order w ... WHERE t.pm_schedule_id = @p0` (`:315-319`) with NO site filter, and the request check `VisibleToAsync` for a PM schedule passes when the requester can view ANY one instance site (`:345-348`: `sites.Any(s => granted.HasForSite(Scheduling, View, s))`). A requester who views one site of a multi-site PM therefore receives the cycles (due dates, outcomes, work-order numbers) of sites they cannot view.
- Fix: (a) the cycles query joins `app.pm_instance i ON i.org_id = t.org_id AND i.id = t.instance_id` (cycle has `instance_id`, `M047_PmCore.sql:469`) and keeps only rows whose `i.site_id` is a site where the REQUESTER holds `scheduling.view` (pass the visible site ids as an array parameter); the packet record and versions are the schedule's own and stay. (b) The packet manifest states "cycles of n sites shown of m" when some were filtered (a neutral line, no site names). Alternative (rejected by default): require view at all instance sites; it would block the legitimate single-site viewer. Ruling (RS, conservative: filter, never widen) in `rulings_A_part1.md`.

### CSE-R6-42 - packet rights checked at request time only (OPEN, Low)

- `RequestAsync` (`:56-67`) checks `records.export` at ALL sites (`:58-60`), `reports.export` (`:60`) and record visibility (`:67`) when the packet is requested. `RunAsync` (`:159-172`) assembles it later as the system actor with the requester's rights evaluated only for COST and comments (`granted = ForUserAsync(requester)` `:165`), and `DownloadAsync` (`:126-138`) checks only `job.CreatedBy == actor.ActorId` (`:130`) and expiry. A requester whose rights were removed (or whose records.export was narrowed to named sites) after the request can still assemble and download the packet.
- Fix: one private rule `RequestRightsAsync(EffectiveAccess granted)` holding the checks of `:58-60` (records.export all sites, reports.export) and reuse it at three places: `RequestAsync` (unchanged answers, 403 `packet_needs_all_sites` and 403 reports.export), `RunAsync` (before assembling: if the requester no longer holds them or no longer sees the record (`VisibleToAsync`), the job ends `failed` with the existing generic failure text and NO file is made; no new audit event is added, the existing failed state and a log line with the job id only are used), and `DownloadAsync` (403 with the same codes, no file bytes, no download audit row, before the file is read). `CanRequestAsync` (`:45-50`) shares the rule (CSE-R6-31, which adds reports.view, is CO-R7-13; keep the two compatible).

### S1 - cmp_legal_holds lacks the all-sites check (OPEN, Low, below the bar; verifier: Confirmed Low)

- The compliance report definition `ComplianceReports.cs:79-82` is `new(LegalHolds, "Records on legal hold", Family, [...], RecordsView, "...", OrgWide: true)` with NO `AllSites: true`, while the same data as a dataset (`ReportDatasets.cs:437-441`, `LegalHolds` ... `AllSites: true, OrgWide: true`) has it, and `ReportBuilder.cs:165` enforces `ds.AllSites && !scope.AllSitesVisible`. Qualifications in the same file has it (`ComplianceReports.cs:68`). A holder of `records.view` at one site reads the org-wide hold list through the compliance route.
- Fix: add `AllSites: true` to the `LegalHolds` definition (`ComplianceReports.cs:82`), enforcing the same refusal the builder already gives for the dataset. Ruling (RS1, conservative): legal holds are org-wide records, so the report needs the source at every site. Note the candidate's remark "no new exposure; `/records/holds` is already org-wide for `records.view`": that holds, so this aligns the report with RS1 and does not change `/records/holds`; whether `/records/holds` itself should need all sites is a ruling for Scott (Open questions).

### S2 - shared dashboard report tile shows the report NAME without a site check (OPEN, Low)

- `DashboardService.ReportTileAsync` (`:565-592`): for a saved-report tile whose owner is someone else, a role-share recipient passes the share check (`:581-586`) and the tile is returned with `report.Name` and a link (`:589-591`) without evaluating whether the viewer may run the report's dataset at any site. No rows are shown, only the name (`SavedReport.Name`), which can itself be disclosing ("Legal hold list - Plant 4").
- Fix: for a non-owner viewer, evaluate the viewer's access to the saved report's dataset through the same gate the saved-report run uses (`gate.ScopeAsync(<dataset sources>, null, ct)` from the catalog entry of `report.DatasetCode`; a `ForbiddenException` or a catalog source the viewer does not hold means "cannot run"); when it fails, return the existing `Notice(DashboardDefinitions.ReportHidden)` ("You cannot see this report"), never the name. The owner's own tile is unchanged.

**REUSE (confirmed paths):** `ReportAccess.CoversAsync`/`ScopeAsync` rules, `InventoryAccess.SitesAsync` and `ImportLookups.UsableSitesAsync`, `RecordPacketService` checks and the job's failed state, `ReportDatasets.LegalHolds` definition as the model for `AllSites`, `DashboardDefinitions.ReportHidden`, the packet audit events. **NET-NEW:** `InventoryAccess.CanSeeCostsAtEverySiteAsync`, the PM-cycle site filter, `RequestRightsAsync`, the viewer scope check in the tile. No migration, no new permission, no new table, no new audit event (the packet events and failure state are reused).

**Blast radius.** The three inventory CSV layouts (cost columns now conditional on every-site coverage; the existing tests for a view_costs holder at all sites stay green), PM audit packets, the `cmp_legal_holds` route and its scheduled/exported variants, dashboard tiles of shared saved reports. Packet bytes for work-order and asset packets are unchanged. Risk Low-Medium.

**Permissions.** No new verb. Rules tightened: inventory export cost needs `work_orders.view_costs` at every export site; packet assembly and download need `records.export` at all sites and `reports.export` at the time of use; `cmp_legal_holds` needs `records.view` at all sites; a shared report tile needs the viewer's own dataset access.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: an audit packet is evidence handed outward; its rights must hold when it is made and when it is taken, not only when it was asked for [INF].
- Priya Nair [SME]: the report engine already encodes the every-site cost rule; exports that bypass it make the product answer the same question two ways [INF].
- Marcus Delacroix [SME]: a PM that spans plants is normal; showing the cycles of a plant the requester cannot see is a disclosure even when they can see the schedule [INF].

## Acceptance

### CO-R7-7-AC1: CSE-R6-45 red test, mixed-site cost holder gets no cost columns
- **Given** a user with `inventory.export` at sites 1 and 2, `work_orders.view_costs` at site 1 only, and stock with costs at both sites
- **When** the parts, stock-by-bin and ledger CSVs are exported
- **Then** none contains a cost header or value ("Average unit cost", "Value", "Last receipt"), the audit payload records `costs = false`, the file is otherwise identical to the no-cost layout, and the test fails on main aa4bbb2 (the cost columns are present)

### CO-R7-7-AC2: CSE-R6-45 sibling paths
- **Given** a user with view_costs at every export site, a user with no view_costs, and a user with `inventory.export` at site 1 only plus view_costs at site 1
- **When** each exports
- **Then** the first gets cost columns, the second none, the third gets cost columns (the export covers only site 1); the on-screen part and stock reads are unchanged for all three

### CO-R7-7-AC3: CSE-R6-41 red test, PM packet cycles are limited to viewable sites
- **Given** a PM schedule with instances at sites 1 and 2, cycles at both, and a requester with `scheduling.view` at site 1 only (and records.export all sites, reports.export)
- **When** the PM packet is requested and assembled
- **Then** the `cycles` JSON and CSV contain only site 1 cycles, no work-order number of a site 2 cycle appears anywhere in the ZIP (records, audit trail, CSV), the manifest line states the filtered count without names, and the test fails on main (site 2 cycles are present); a requester who views both sites gets every cycle (control)

### CO-R7-7-AC4: CSE-R6-42 red tests, rights are rechecked at assembly and download
- **Given** a queued packet whose requester then loses `records.export` at all sites (narrowed to one site) before the job runs, and a ready packet whose requester loses `reports.export` before downloading
- **When** the job runs and the download is attempted
- **Then** the job ends `failed` with no file stored, and the download answers 403 with no bytes and no `reporting.packet.downloaded` row; with the rights intact both succeed (control); a packet of another user stays 404

### CO-R7-7-AC5: S1 red test, legal-holds report needs the source at every site
- **Given** a user with `records.view` at one site only and a user with it at all sites
- **When** each runs `cmp_legal_holds` (screen, CSV and the dataset route)
- **Then** the first is refused with the same 403 the `LegalHolds` dataset gives, the second gets the rows; the other compliance reports are unchanged

### CO-R7-7-AC6: S2 red test, a shared tile does not show the name to a viewer who cannot run the report
- **Given** a saved report on the legal-holds (or any site-scoped) dataset shared by role, a dashboard tile of it, and a role-share recipient who lacks the dataset's source at every site
- **When** the recipient opens the dashboard
- **Then** the tile reads "You cannot see this report" with no name and no link; the owner and a recipient who holds the source still see the name and link (controls)

### CO-R7-7-AC7: tenant isolation and no new exposure
- **Given** organizations A and B with packets, holds and shared tiles
- **When** a user of B calls the same routes with A's ids
- **Then** 404 as before, and no row, name or file of A appears in B

## Out of scope here

CSE-R6-31 (`canRequestPacket` without reports.view) and CSE-R6-48 (downtime rate as cost information), both CO-R7-13; CSE-R6-39/40/43/44 packet held-file filter, asset WO link, CSV numbers, export event (CO-R7-11); the on-screen inventory cost reads; `/records/holds` itself.

## Open questions

- Scott: should the on-screen inventory cost reads (parts list, stock, ledger, count sheets, transfers) also use an every-site rule? Today they are per-row at the site; CSE-R6-45 names only the exports. Default: no change.
- Scott: should `/records/holds` itself require `records.view` at all sites, matching RS1 for the report? Default: no change, only the report aligns.
- Spec-accuracy notes: the candidate cites `InventoryAccess.cs:50` (confirmed) and says "inventory exports gate cost on view_costs at ANY site" (confirmed for the three CSV exports at `InventoryExports.cs:27, :67, :101`; the same helper also drives six on-screen reads). The candidate cites `RecordPacketService.cs:341 (:312-316), :159-172, :126-138`: on main the PM parts are `:309-336` (`costs` at `:312`, cycles SQL `:315-319`), visibility `:338-349`, run `:159-172`, download `:126-138`. The candidate cites `ComplianceReports.cs:79-82; ReportDatasets.cs:441` for S1: confirmed (definition `:79-82` without `AllSites`; dataset `:441` with it). S2 cited only as "dashboards / role-share": the code is `DashboardService.cs:565-592`.

## Test notes

integration (T-I): Run7 `InventoryExportCostScopeTests` (AC1, AC2), `RecordPacketRightsTests` (AC3, AC4), `ComplianceLegalHoldsScopeTests` (AC5), `DashboardSharedTileTests` (AC6); isolation checks (AC7) join the existing isolation theory. structural (T-S): none new (no new constants). Regression nets: Run 5 inventory export tests, Run 6 packet tests (K329/K330), Run 6 dashboard and compliance report tests whole.

## Resolution (Run 7 Developer)

- Evidence: commit f41d5fa. Run7 DisclosureTests AC1, AC3-AC6 red first then green; Run6 R4PacketTests, R3DashboardTests, R2ComplianceTests green.
- Disposition: resolved, verified by the targeted integration suites (not yet live-verified on a running stack; the Gate 4 full regression is owed)
