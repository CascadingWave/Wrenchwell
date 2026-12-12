# Functional Spec - Wrenchwell - Reporting and KPIs (v1)

**File:** FunctionalSpec_Wrenchwell_Reporting_v1.md | **Version:** 1 | **Date:** 2026-11-09 | **Mode:** change to an existing product (Run 6, Stage 3; slice S5 Reporting and KPIs; rounds R1 to R4) | **Status:** Draft for Gate 2 (autonomous; screens carry ui_reviewed: auto)
**Module:** Reporting (slug `rpt`; new module pair `Wrenchwell.Modules.Reporting` + `.Reporting.Contracts`, addendum D1; logical domain "Reporting", LDM v2 plus addendum section 3). It reads other modules only through their Contracts and reads data through `AppDbContext` and the `reporting.v_*` views (`ModuleReferenceTests` holds).
**Extends (existing specs, named so nothing is re-specified):** Assets (`FunctionalSpec_Wrenchwell_Assets_v1.md`: assets, downtime cost rate, data quality), Work Orders (`..._WorkOrders_v1.md`: order facts, cost roll-up, view_costs), Preventive Maintenance (`..._PreventiveMaintenance_v1.md`: `pm_cycle`, `pm_kpi_definition`, PM compliance), Inventory (`..._Inventory_v1.md`: ledger, average cost, counts, calibration), Purchasing (`..._Purchasing_v1.md`: orders, receipts, lead times, export cap and `PurchasingEvents` pattern), Audit and Records (`..._AuditAndRecords_v1.md`: audit writer, retention registry, legal hold, audit packet), Clocks (`..._Clocks_v1.md`: clock breach facts for response and compliance reports), Identity and Access (`..._IdentityAndAccess_v1.md` and `_v2_Addendum.md`: permission areas in four places, baseline roles, service accounts and API keys), Notifications and Intake (`..._NotificationsAndIntake_v1.md`: `INotifier`, outbox, notification types). Companion specs that also exist and are only read: Requests, Planning, Projects, Closeout, Inspections, Automation, Platform and Tenancy.
**Binding inputs (read in this order):** `Runs\Run6\work\stage3_brief.md`, `Architecture\Wrenchwell_Run6_Architecture_Addendum_v1.md` (D1 to D15, D21 to D23, D26 to D28 are built here; D16 to D20 are platform decisions cited only as seams; RS1 to RS12), `Runs\Run6\work\stage3_registry.md` (screen ids, rounds), `grounding_A.md` (code on disk at main 04482a9), `grounding_B.md` (29 S5 rows, KPI catalogue section 5, gaps section 6), `grounding_C.md` (carry-overs), `Business_Requirements\...G-reporting-and-kpis.md`, `Personas\` (AI lenses), `Wrenchwell_UI_Standard.md` sections 9 to 11, `Podium2_Modeling_Standard.md` section 6 and 7 (control check), precedents `FunctionalSpec_Wrenchwell_Inventory_v1.md` and `_Purchasing_v1.md` (structure only).
**Claim tags:** REUSE (path; B = `backend\src`, F = `frontend\src\app`, T = `backend\tests`, all in `C:\REPOS\Wrenchwell_run6`, read this session through grounding_A unless stated), NET-NEW, `[V]` read, `[SME]` persona judgment (AI lens, not a practitioner; no legal or compliance sign-off), `[INF]` inferred, `[U]` unverified, grounded by search only (terms named). **RS** = Ruling for Scott (tenant isolation, roles, audit, retention, export, cost disclosure: the stricter option is built). Values marked "orchestrator default, to confirm" live in rule data or KPI version parameters, never in code (`[RuleGoverned]`, `RuleGovernedLiteralTests`).
**Registry size (this spec):** 22 screens (`scr-rpt-*` 16 and `scr-kpi-*` 6, section 20), 7 state tables (KPI version, KPI alert rule, snapshot, budget, saved report and dashboard, report schedule, delivery), 16 tables, 18 datasets, 50 KPI definitions, 30 catalogue reports, 26 audit event names, 67 business rules, 45 error codes, 6 processes with a control check.

## 0. Plain statements that bind this spec
1. **No KPI value is a source of truth.** Every figure is computed from records by deterministic code under the KPI definition version in force, or read from a snapshot that carries that version and an "as of" time. Nothing is typed in by hand except targets, budgets and thresholds (D5). A KPI computed differently from its displayed definition is a Tier 1 finding (`domain-rules.md:125`): the displayed formula text is BUILT from the saved parameters by the same code that computes.
2. **Reporting never widens access (RS1).** Report access is necessary, not sufficient: every dataset names its source area and verb and the caller must hold that verb at the site of each row. Cost columns are OMITTED (absent, never zero) without `work_orders.view_costs` at the site; purchasing prices need `purchasing.order` or `purchasing.approve` (K250). A shared dashboard or saved report shows each viewer only what that viewer may see. API keys never see costs (`MachineActions` excludes `view_costs`; D16).
3. **PDF is PARTIAL by ruling (RS4).** No PDF engine exists (D58; `Purchasing` spec 0.1). RPT-03, RPT-21, RPT-23 and RPT-17 deliver a print view (browser print), CSV, and for packets a ZIP of an HTML readable view plus CSV and JSON. Nothing is sent outside the organization: email is ENQUEUED through `INotifier` to USERS only (never to vendor or free-text addresses) and links, never attachments (RS3).
4. **Scheduled delivery evaluates the RECIPIENT (RS3).** The Worker runs as the system actor, which bypasses per-user access (`InventoryAccess.IsSystem`, grounding_A 3.5). The job therefore calls `IAccessEvaluator.ForUserAsync(recipient)` for every recipient and builds that person's content only.
5. **No user DELETE anywhere in this module.** Retire and supersede only; no DELETE grant on any new table; snapshots, versions, deliveries and webhook events are append-only (D21, D22). RS (retention).
6. **Money is USD only, English only, no accessibility work (rescinded 2026-11-04).** The existing skip link and contrast tests stay. No benchmark claim anywhere (DG2): targets are customer-set.
7. **The personas are AI lenses, not experts.** Every default formula and threshold below is an "orchestrator default, to confirm with a practitioner" (RS12) and carries a version, so a changed formula never rewrites history.

## 1. Purpose and scope
Reporting turns the records the other modules keep into answers a maintenance leader can act on: the standard report catalogue, a restricted report builder, role and custom dashboards, an operations-leader page, a versioned KPI library with targets, trend and threshold alerts, budgets, compliance and data-quality reports, scheduled delivery with a delivery log, and one export path (streamed CSV, print view, audit packet).

**Built here:** RPT-01 catalogue, RPT-02 builder, RPT-03 scheduled delivery (PARTIAL: no PDF, enqueued email), RPT-04 threshold alerts (in-app plus enqueued email), RPT-05 site and role respect, RPT-06 no tier gating, RPT-07 live lists and cached analytics with "as of", RPT-08 KPI library with versions, RPT-09 work KPIs, RPT-10 asset and reliability KPIs, RPT-11 cost KPIs, RPT-12 inventory KPIs, RPT-13 settings that change what reports show, RPT-14 targets and trend, RPT-15 compliance reports (permit log and legal hold show "not set up", PARTIAL), RPT-17 audit packet (core record, queued, ZIP; PARTIAL: no PDF), RPT-18 data-quality dashboard and report, RPT-19 role dashboards, RPT-20 operations-leader page, RPT-21 monthly executive summary (print view plus recorded delivery; PARTIAL), RPT-22 custom dashboards, RPT-23 export (CSV plus print view; PARTIAL), RPT-24 read endpoints and BI views (API Must; views Should, installed mode only, D27), RPT-27 budgets; and the reporting carry-overs: CO-R6-6 (K244 streaming for ALL exports, CSE-R5-48 neutralisation widening, dead `LowStockAsync` removed) as section 15.
**Cited, not specified here (platform companions, listed in section 20.3):** PLT-29 API policy and OpenAPI (D16), PLT-30 webhooks (D17), PLT-31 import and export catalogue page (D18), PLT-32 sandbox (D19), PLT-54 onboarding wizard (D20). Their screens are in the registry and appear in this spec only where they touch reporting data.
**Deferred with reason (stated, not silent):** PDF output (RS4); outbound mail to non-users or with attachments (no egress); a GL feed or budget import from an accounting system (RPT-27 is entered by an administrator, D7); BI connectors (Later per G:49); RPT-16 pack reports and RPT-25 platform operator page (not S5; operator reporting across tenants would breach `OperatorBoundaryTests`); RPT-26 natural-language reporting (AI, Later); formulas, joins across datasets and pie charts in the builder (D10); per-asset-class site overrides of KPI rules (one rule set per organization; section 12.6); a result cache layer (snapshots only, section 6.3); permit log and legal-hold reports (Safety pack, Module K not built: "not set up" tiles).

## 2. Common behaviours (apply to every screen, endpoint and job in this spec)
1. **Tenant and site scope (RS1).** Every table carries `org_id` with FORCE RLS (D22). Another organization's KPI, report, dashboard, schedule or snapshot answers 404 with the same body as a missing one. A report row outside the caller's sites is absent; a record id outside the caller's sites answers 404, never 403 (REUSE `SitesAsync`, `HasForSiteAsync`, `EnsureVisibleAsync`, `InventoryAccess.cs`, grounding_A 4.3). Missing verb answers 403 and the menu entry is hidden when the verb is missing (no "offered but refused", Purchasing lesson D2/D3). Reporting lives strictly inside the tenant scope: a hosted operator never reads tenant report data (`OperatorBoundaryTests` extended to name the Reporting module; RPT-05, PLT-43).
2. **One gate.** One `ReportAccess` service (NET-NEW, `Wrenchwell.Modules.Reporting`) is used by catalogue reports, builder, dashboards, exports, schedules, packets and the API reads. It returns, for a dataset and a caller (or a named recipient): the allowed site set, whether cost columns may appear per site, and whether purchasing prices may appear. No endpoint builds its own filter (structural test: any class in the module that queries a dataset must call `ReportAccess`).
3. **Audit.** One event per transition through `IAuditWriter.WriteAsync(new AuditEntry(...))` in the same unit of work, so a failed audit write rolls the change back (REUSE `Audit.Contracts/AuditContracts.cs:19-21`). Names are three segments in one contract class `ReportingEvents` (section 18) with a registry structural test (REUSE pattern `PurchasingEvents`, `Structural/Run5RoundR3Tests.cs:226`). Payloads never hold row data, recipient addresses, tokens or cost values of a refused viewer. Actor kinds: human, system (jobs), import.
4. **No delete.** No DELETE grant, no delete control, `tg_reject_delete` on every table (REUSE trigger family M033/M065). Objects are retired (`retired_at`), versions are superseded, schedules are retired.
5. **Time.** Every period boundary is a local date in the SITE time zone through `SiteDateMath`/`BusinessDate` (REUSE `Data/BusinessDate.cs`, `Data/TimeZones.cs`); an organization-wide figure is the sum of site-local periods and is labelled "site-local days". The schedule time of day is in the organization time zone. The browser only formats. "Today" for an overdue test is the site's today.
6. **As-of label.** Every table, tile and chart that reads a snapshot, and every KPI card, shows `.ww-asof` (REUSE class, `ww.css:312`) "As of <computed_at> (<site time zone>)". Live lists (operational lists) are never cached and say "Live" (RPT-07). Printed and exported reports carry the same label in the header lines (CSV: leading comment rows are NOT used; the label travels in the file name and the audit event, and in a final `as_of` column only for snapshot datasets).
7. **Numbers.** Percent and ratio values `numeric(18,4)` stored, shown with the unit's decimal places; money `numeric(14,2)` USD, never double; counts `integer`; durations in hours `numeric(18,4)`. A value that cannot be computed is NULL with a reason code (`not_available`, `not_set_up`, `no_data`, `restricted`), never 0 and never blank (Raymond: month with no closed work orders shows "No data this period").
8. **Concurrency and idempotency.** Mutable rows carry `row_version` (`tg_bump_row_version`); a stale write answers 412 with the server values (REUSE conflict banner). State-changing endpoints take `X-Client-Operation-Id` (REUSE `app.idempotency_key`, `ClientOperations.cs`); creates accept a client UUIDv7. Export and packet jobs are idempotent by that id (D26).
9. **Words.** KPI, Report, Dashboard, Tile, Target, Threshold, Snapshot, Schedule, Delivery, Recorded, Skipped, Print view, As of, Not available for your role. Menu group "Reports". The product never says "sent" for an enqueued or recorded delivery: it says "Recorded as delivered in the application" or "Email queued". Demo copy avoids the banned words list (`offline`, `PDF`, `push`, `later release`, `prevent`, `safety`; self-test REUSE) except where this spec states PDF is partial.
10. **Forms and bundle (D23).** Stable `data-ww-form` names (section 20.2), keys in one constant, Cancel clears its key; ONE lazy parent route `reports`; charts are a hand-written lazy SVG component set (sparkline, bar, line with target); no chart library; the initial bundle (599.96 of 600 kB at Run 5) is never raised; phone layout at 320 px for dashboards and the report viewer.
11. **Online only.** No offline sync, no push. Reports need a connection.
12. **Rule data and literals.** Every threshold (RAG bands, row caps, timeouts, cooldown limits, age buckets, top-N, stale days) is rule data or a KPI version parameter, read through `RuleLookup` (REUSE `Data/RuleLookup.cs:16-52`); KPI compute and RAG functions carry `[RuleGoverned]` (REUSE `SharedKernel/RuleGoverned.cs`; no numeric literal other than 0 or 1).

## 3. Entities
| LDM id | Entity | Class | Managed in | Tag |
|---|---|---|---|---|
| R1 | KPI definition (`kpi_definition`) | Aggregate root | scr-kpi-library | NET-NEW (pattern REUSE `app.pm_kpi_definition`, `Run4PmGeneration.cs`, `PmRules.cs:38-69`) |
| R1 | KPI definition version (`kpi_definition_version`) | Child (opened from its definition; drafts and approval on scr-kpi-version) | scr-kpi-version, scr-kpi-settings | NET-NEW |
| R2 | KPI target (`kpi_target`) | Aggregate root | scr-kpi-targets | NET-NEW |
| R2 | KPI alert rule (`kpi_alert_rule`) | Aggregate root | scr-kpi-alerts | NET-NEW |
| R2 | KPI alert recipient (`kpi_alert_recipient`) | Child | scr-kpi-alerts | NET-NEW |
| R2 | KPI alert firing (`kpi_alert_firing`, append-only) | Child | scr-kpi-alerts history tab | NET-NEW (added by this spec) |
| R3 | KPI snapshot (`kpi_snapshot`) | Aggregate root (written by the job only; no create screen) | scr-kpi-trend, tiles, scr-rpt-ops-leader | NET-NEW |
| R4 | Report budget (`report_budget`) | Aggregate root | scr-rpt-budgets | NET-NEW |
| R5 | Saved report (`saved_report`) | Aggregate root | scr-rpt-saved, scr-rpt-builder | NET-NEW |
| R5/R6 | Report share (`report_share`, role or site) | Child of saved report or dashboard | scr-rpt-saved, scr-rpt-dash-edit share dialog | NET-NEW (added by this spec; D11 names visibility, RPT-02 and RPT-22 name role or site) |
| R6 | Dashboard (`dashboard`) | Aggregate root | scr-rpt-home, scr-rpt-dash-list, scr-rpt-dash-edit | NET-NEW |
| R6 | Dashboard tile (`dashboard_tile`) | Child | scr-rpt-dash-edit | NET-NEW |
| R7 | Report schedule (`report_schedule`) | Aggregate root | scr-rpt-schedules, scr-rpt-schedule-form | NET-NEW |
| R7 | Schedule recipient (`report_schedule_recipient`) | Child | scr-rpt-schedule-form | NET-NEW |
| R7 | Schedule run claim (`report_schedule_run`) | Child (job-written, D26 claim row) | scr-rpt-deliveries run view | NET-NEW |
| R7 | Delivery (`report_delivery`, append-only log) | Child of schedule (also for the executive summary) | scr-rpt-deliveries | NET-NEW |
| R9 | Export job | Not a table: `background_job_record` kind `report_export` and `audit_packet` | scr-rpt-viewer, scr-rpt-packet | REUSE `background_job_record` (`ExportService.cs:232-246`), NET-NEW kinds |
| - | Report definition (catalogue, code) | Not an entity: typed `ReportDefinition` in code | scr-rpt-catalog | NET-NEW |
| - | KPI platform default sets | Seed data `system-seed.json` (new top-level key `kpi_defaults`) copied per org by the baseline upgrade | scr-kpi-library | NET-NEW (REUSE `SystemSeeder`, `TenantBaselineUpgrades.cs`) |
| - | Read views `reporting.v_*` | Views | datasets | NET-NEW (REUSE schema and `security_invoker` pattern, `M011_ReportingViews.sql`) |
| - | Existing: `work_order`, `work_order_status_event`, `work_order_asset`, `work_order_closeout`, `work_order_clock`, `pm_cycle`, `pm_kpi_definition`, `asset_status_event`, `downtime_cost_rate`, `stock_transaction`, `stock_balance`, `part_cost`, `purchase_order*`, `po_receipt*`, `data_quality_item`, `reminder_log`, `notification`, `outbox_message`, `file_object` | Existing | datasets and seams (section 24) | REUSE |

Aggregate-boundary note (Modeling Standard 6.2): versions, recipients, firings, shares, tiles, run claims and deliveries are managed inside their aggregate's screen as tabs or sections and have no screen of their own, except that the KPI version draft and approval console (`scr-kpi-version`) and the delivery log (`scr-rpt-deliveries`) are process-specific screens DECLARED by this module and registered back into it (Modeling Standard 6.3). The snapshot is an aggregate root because the job (not a user) creates and supersedes it; its only user surface is trend and tile display.

## 4. Aggregate - KPI definition and version - `agg-kpi-definition` (RPT-08, RPT-13; D4, D7, D8)
Migration slot M069 (reporting core; the Developer decides the final number; M001 to M068 are frozen). Platform default definitions are seeded from `system-seed.json` and copied per organization by the baseline upgrade (version 1, Approved, effective at seeding).

### 4.1 Fields - kpi_definition
| Field | Type | Constraint |
|---|---|---|
| id, org_id | uuid | composite PK, UUIDv7 CHECK |
| code | text | required, `^[a-z][a-z0-9_.]{2,59}$`, unique per org among all rows (never reused); equals the platform default code for seeded KPIs (catalogue, section 12) |
| name | text | required 2 to 120 |
| family | text | CHECK `work, pm, reliability, cost, inventory, purchasing, data_quality, compliance` |
| unit | text | CHECK `percent, count, hours, days, usd, ratio` |
| direction | text | CHECK `higher_better, lower_better, none` (feeds RAG; `none` = no colour) |
| grain | text | CHECK `site_period, site, asset_class, priority, asset, part` (the finest grouping the KPI supports) |
| compute_key | text | required; the code of the compute function in the code registry (`KpiComputeRegistry`); an unknown key is refused at seeding; never edited after creation |
| needs_cost | boolean | default false; true means every figure needs the cost gate (D3) |
| source_note | text null | up to 500 (where the KPI comes from; orchestrator default text; no benchmark claim) |
| platform_default | boolean | true for seeded rows (cannot be retired, only superseded by a version) |
| retired_at, retired_by, retired_reason | timestamptz, uuid, text null | paired by CHECK (REUSE retired idiom, grounding_A 2.3); only org-created custom KPIs may retire (none are creatable in this run: the library is the seeded catalogue, BR-RPT-08) |
| row_version, created_at/by, updated_at/by | | |
Indexes: PK; `uq_kpi_definition_code (org_id, code)`; `ix_kpi_definition_family (org_id, family)`.
Constraints: `ck_kpi_definition_needs_cost_unit` (a `usd` unit KPI must have `needs_cost = true`); trigger `tg_immutable_keys` on `code`, `compute_key`, `family`, `unit`.

### 4.2 Fields - kpi_definition_version (append-only history; the pattern of `app.pm_kpi_definition`)
| Field | Type | Constraint |
|---|---|---|
| id, org_id | uuid | composite PK |
| kpi_definition_id | uuid | composite FK (org_id, kpi_definition_id) |
| version_no | integer | >= 1, unique per KPI, assigned by the service as max + 1 |
| status | text | CHECK `draft, approved, superseded` (state table 4.3) |
| parameters | jsonb | required; typed per KPI by the parameter schema in code (names, types, ranges, enumerations); validated on every write; example `{"grace_days":0,"overdue_basis":"due_date"}` |
| formula_text | text | required, 20 to 2000, BUILT by `KpiFormula.Build(kpi code, parameters)` (REUSE pattern `PmKpi.FormulaText`, `PmRules.cs:38-69`); never accepted from the client |
| inclusion_rules | text | required, built the same way (what is counted, what is excluded and counted separately) |
| time_basis | text | required, built (for example "Due date in the site time zone; periods are site-local days") |
| effective_from | date | required; must be today or later (org zone) when the draft is saved AND when it is approved (BR-RPT-14) |
| effective_to | date null | set when the next version is approved (the previous version's `effective_to` = next `effective_from` minus one day) |
| change_reason | text | required 5 to 500 for version_no > 1 |
| citation | text null | up to 300 ("orchestrator default 2026-11-09, to confirm" on seeded rows; RS12) |
| created_by, created_at | uuid, timestamptz | required |
| approved_by, approved_at | uuid null, timestamptz null | paired; `ck_kpi_version_separate_approver CHECK (approved_by IS NULL OR approved_by <> created_by)` (RS2) |
| superseded_at, superseded_reason | timestamptz null, text null | paired; reason CHECK `replaced, discarded` |
| superseded_by_version_id | uuid null | the approved version that replaced it; null when discarded |
| row_version | integer | bumped on draft edits |
Indexes: PK; `uq_kpi_version_no (org_id, kpi_definition_id, version_no)`; `uq_kpi_version_one_draft (org_id, kpi_definition_id) WHERE status = 'draft'` (one open draft per KPI); `uq_kpi_version_effective (org_id, kpi_definition_id, effective_from) WHERE status = 'approved'` (no two approved versions start on the same day); `ix_kpi_version_in_force (org_id, kpi_definition_id, effective_from DESC) WHERE status = 'approved'`.
Triggers: `tg_kpi_version_guard` allows only (a) edits of `parameters`, `effective_from`, `change_reason` and the built text while status = draft, (b) draft > approved setting `approved_*` once, (c) approved > superseded setting `superseded_*` once, (d) draft > superseded (discard). Any other UPDATE is refused (`WW002`). `tg_reject_delete`, `tg_reject_truncate`. Grants SELECT, INSERT, UPDATE (no DELETE).
**Version in force** for a KPI on a date D = the approved version with the greatest `effective_from <= D` (one indexed read; REUSE the idea of `RuleLookup.GetAsync(set, key, asOf)`, `Data/RuleLookup.cs:16-52`). A period's value uses the version in force on its END date (`period_end`), recorded on the snapshot (D4).

### 4.3 State table - KPI definition version (UI Standard section 11)
States: Draft, Approved, Superseded. Terminal: Superseded.
| # | Transition | From | To | Who may do it | Guards | Audit event |
|---|---|---|---|---|---|---|
| KV1 | draft a version | (none) | Draft | `reports.edit` (settings changes: `reports.administer`, BR-RPT-15) | no other Draft exists for the KPI (409 `kpi_draft_exists`); parameters valid (422 `kpi_parameter_invalid` with field errors); `effective_from` >= today; reason required for v >= 2; the parameters differ from the version in force (422 `kpi_no_change`) | `reporting.kpi.version_drafted` |
| KV2 | edit the draft | Draft | Draft | the drafter, or `reports.administer` | optimistic `row_version` (412); same validation; text rebuilt | `reporting.kpi.version_drafted` (payload kind `edited`) |
| KV3 | approve | Draft | Approved | `reports.approve` AND a person other than `created_by` (`IApprovalPolicy.EnsureSeparateApprover`, REUSE `Config.Contracts/ConfigContracts.cs:40-44`; the fixed separation, not the switchable creator-cannot-approve setting) | `effective_from` still >= today (409 `kpi_effective_date_passed`: edit the date, which keeps it a Draft); the previous approved version gets `effective_to`; the previous version becomes Superseded (KV4) in the same unit of work | `reporting.kpi.version_approved` |
| KV4 | supersede (replaced) | Approved | Superseded | system, in the KV3 unit of work; the superseded row stays the version in force until the new `effective_from` | - | `reporting.kpi.version_superseded` (kind `replaced`) |
| KV5 | discard a draft | Draft | Superseded (reason `discarded`) | the drafter, or `reports.administer` | reason required | `reporting.kpi.version_superseded` (kind `discarded`) |
A version is never edited after approval and never deleted. A Superseded version stays readable and remains the version of every snapshot computed under it.

### 4.4 Behaviours
- **Seeded catalogue (section 12).** 50 KPI definitions with version 1 Approved are copied into every organization by the baseline upgrade (REUSE `Hosting/TenantBaselineUpgrades.cs`; test: an organization created before this run receives all rows once, idempotent). New organizations receive them at provisioning (REUSE `Modules.Tenancy/TenantProvisioning.cs`).
- **What a version may change.** Only the parameters declared by the KPI's parameter schema (section 12). The compute code, unit and grain are code; changing them is a product change, not a setting.
- **Settings are versions (D8, RPT-13).** The overdue rule (`wo.overdue_count` parameters `grace_days`, `overdue_basis`), the schedule-compliance basis (`wo.schedule_compliance` parameter `basis` = `count` or `hours`), the downtime cost rate (`cost.downtime` parameters `rate_source`, `flat_usd_per_hour`) and the slow-mover days (`inv.slow_movers` parameter `no_issue_days`) are edited on `scr-kpi-settings`, a front end to the same draft and approve path: saving creates a Draft; a different holder of `reports.approve` approves it; it takes effect on its `effective_from` (a future date). The KPI card shows the setting in force beside the number ("Overdue: past due date plus 0 grace days, version 2 from 2026-12-01").
- **No history rewriting.** A new version creates new snapshots only. A period that ended before `effective_from` keeps its snapshot, version and number. Trend charts mark "definition changed" at the boundary (a vertical tick with both version numbers). A recompute under the current version goes through SN2 (6.2) and needs a reason; it supersedes, never overwrites.
- **Imported and excluded records.** Imported records (`imported = true`) and orders with `kpi_excluded = true` are excluded from every KPI by default and COUNTED on the card ("12 imported orders excluded"). Including imported records is a version parameter `include_imported` (default false) and so needs the different-approver path.
- **PM compliance reuses the existing definition.** `pm.compliance` reads `app.pm_cycle` rows carrying `kpi_definition_version` from `app.pm_kpi_definition` (REUSE, PM spec). That table stays the source of grace days and counting values (`excluded | not_completed | completed_if_survivor_on_time`) and keeps its own approval path; the reporting version of `pm.compliance` stores a pointer `pm_kpi_definition_version` in its parameters and builds its text from the PM definition's `FormulaText` (never a second derivation, `stack-rules.md:38`). Grace and counting rules are changed in the Scheduling screen as today; Reporting shows them (spec-accuracy note SA-3).
- **Approver notice.** Saving a Draft notifies every holder of `reports.approve` other than the drafter (notification type `kpi_draft_pending`, in-app plus enqueued email, link to `scr-kpi-version`; NET-NEW seed).
- **Compute purity.** Each compute function is a pure function of (parameters, source rows, site date); the structural test `KpiComputeDeterminismTests` runs each function twice on one fixture and compares, and checks `[RuleGoverned]` on every compute class.

### 4.5 Actions, permissions, screens (KPI definition and version)
| Action | Permission | Screen and control | Audit |
|---|---|---|---|
| List, search, filter KPIs by family; open the definition card (formula, inclusion, time basis, version, source note) | `reports.view` (plus catalogue access rule BR-RPT-05) | scr-kpi-library: search, family filter, row open | none |
| Draft a version | `reports.edit` | scr-kpi-version "New draft" | `version_drafted` |
| Edit or discard a draft | drafter, or `reports.administer` | scr-kpi-version "Save draft", "Discard draft" (reason) | `version_drafted`, `version_superseded` |
| Approve a draft | `reports.approve`, different person | scr-kpi-version "Approve" (disabled for the drafter: "You drafted this version") | `version_approved` |
| See version history and compare two versions | `reports.view` | scr-kpi-version History tab "Compare" | none |
| Edit overdue rule, compliance basis, downtime rate, slow-mover days | `reports.administer` (draft), `reports.approve` (different person) | scr-kpi-settings "Save as draft" | `version_drafted` |
| Export the KPI library (definitions and versions) | `reports.export` | scr-kpi-library "Export CSV" | `reporting.export.created` |

## 5. Aggregate - KPI target and alert rule - `agg-kpi-target` (RPT-14, RPT-04; D8, D9)

### 5.1 Fields - kpi_target
| Field | Type | Constraint |
|---|---|---|
| id, org_id | uuid | composite PK |
| kpi_definition_id | uuid | composite FK |
| site_id | uuid null | null = organization-wide target (applied to the all-sites rollup); else composite FK to site |
| asset_class_id | uuid null | optional (RPT-14 grain); only for KPIs whose grain includes `asset_class` (422 `target_grain_unsupported`) |
| value | numeric(18,4) | required, >= 0 |
| direction | text | CHECK `at_least, at_most` (default from the KPI `direction`; a KPI with direction `none` cannot have a target, 422) |
| effective_from | date | required, today or later (a target is never back-dated, so history cannot be restated; BR-RPT-18) |
| effective_to | date null | set when a newer target for the same scope takes effect |
| note | text null | up to 300 |
| set_by, set_at | uuid, timestamptz | required |
| row_version, created_at/by | | |
Indexes: PK; `uq_kpi_target_scope_from (org_id, kpi_definition_id, coalesce(site_id, zero uuid), coalesce(asset_class_id, zero uuid), effective_from)`; `uq_kpi_target_open (org_id, kpi_definition_id, coalesce(site_id, zero uuid), coalesce(asset_class_id, zero uuid)) WHERE effective_to IS NULL`.
Triggers: UPDATE allowed only on `effective_to` (once); `tg_reject_delete`. Grants SELECT, INSERT, UPDATE. A target edit is a NEW row plus `effective_to` on the previous one (audit before and after).
**Target in force** on date D for a site = the row for that site with `effective_from <= D` and open or `effective_to >= D`; else the organization-wide target; else none ("No target set": the trend shows without a target line, Raymond edge case).
**RAG (rule data `reporting.rag`, default amber band 10 percent of the target value, orchestrator default, to confirm):** green when the value meets the target; amber within the band on the wrong side; red beyond. A KPI with no target shows no RAG colour, only the trend. RAG is computed by a `[RuleGoverned]` function and is never colour-only: the text "On target / Near target / Off target" accompanies the colour.

### 5.2 Fields - kpi_alert_rule (D9)
| Field | Type | Constraint |
|---|---|---|
| id, org_id | uuid | composite PK |
| kpi_definition_id | uuid | composite FK |
| site_id | uuid null | null = organization-wide rollup |
| name | text | 2 to 80, unique among live rules per org (case-insensitive) |
| comparison | text | CHECK `lt, lte, gt, gte` |
| threshold_source | text | CHECK `fixed, target` |
| threshold | numeric(18,4) null | required when `threshold_source = 'fixed'`; null when `target` (the target in force is read at evaluation) |
| cooldown_hours | integer | between rule-data bounds `reporting.alert.cooldown_min_hours` and `..._max_hours` (default 1 and 720; default value 24) |
| state | text | CHECK `active, paused, retired` (5.4) |
| paused_reason, retired_at, retired_by, retired_reason | | paired CHECKs |
| owner_user_id | uuid | the creator |
| row_version, created_at/by, updated_at/by | | |
Indexes: PK; `ix_kpi_alert_rule_eval (org_id, state, kpi_definition_id)`.
**kpi_alert_recipient** (child): id, org_id, alert_rule_id, user_id (USERS only; no address column exists), added_by, added_at, removed_at. Unique `(org_id, alert_rule_id, user_id) WHERE removed_at IS NULL`. At most the rule-data cap (default 25) of live recipients.
**kpi_alert_firing** (append-only; SELECT and INSERT only): id, org_id, alert_rule_id, kpi_snapshot_id, kpi_definition_version_id, period_start, period_end, value, threshold_applied, dedupe_key (`rule id : period_end`), fired_at, notification_count, suppressed_by_cooldown boolean. Unique `uq_kpi_alert_firing_dedupe (org_id, dedupe_key)` (a re-run of the job fires nothing twice).

### 5.3 Behaviours (alerts)
- The snapshot job evaluates active rules after writing each snapshot (`KpiSnapshotJob`, 6.2). There is no second alert mechanism (G:5: Module J owns generic alerting; RPT-04 only supplies KPI triggers, so the trigger is evaluated inside the snapshot job and delivery uses the existing `INotifier`).
- A rule fires when the newly written CURRENT snapshot satisfies the comparison. Fire once per crossing: a rule that fired for a period does not fire again until the value has first been back inside the threshold (hysteresis) OR the cooldown has elapsed, as set by rule data `reporting.alert.refire_policy` (default `after_recovery_or_cooldown`).
- A fired alert sends one in-app notification and one ENQUEUED email through `INotifier` to the live recipients who STILL hold `reports.view` and the dataset source verb at the rule's site at fire time (re-evaluated with `IAccessEvaluator.ForUserAsync`; a lost-access recipient is skipped and the firing records `notification_count`). The notification names the KPI, value, threshold, as-of time and a link; it never carries rows or cost values a recipient may not see (a cost KPI alert goes only to recipients with `view_costs` at the site). Notification type `kpi_alert_fired` (NET-NEW seed in `system-seed.json` `notification_types` and `notification_templates`).
- RPT-04 is PARTIAL only where the organization has no mail server (as today; REUSE `OutboxDelivery`, MailKit through the organization's own SMTP): the in-app notice and the recorded firing still happen.
- A rule on a KPI the rule's owner could not view at the site is refused on save (and again at fire time); a rule on a cost KPI needs the owner to hold `view_costs` at the site.

### 5.4 State table - KPI alert rule
States: Active, Paused, Retired. Terminal: Retired.
| # | Transition | From | To | Who may do it | Guards | Audit event |
|---|---|---|---|---|---|---|
| AR1 | create | (none) | Active | `reports.edit` | KPI has a target or a `fixed` threshold; recipients valid; owner may view the KPI at the site | `reporting.alert.rule_saved` |
| AR2 | edit | Active; Paused | same | `reports.edit` | `row_version` | `reporting.alert.rule_saved` (kind `edited`) |
| AR3 | pause | Active | Paused | `reports.edit` | reason | `reporting.alert.rule_saved` (kind `paused`) |
| AR4 | resume | Paused | Active | `reports.edit` | - | `reporting.alert.rule_saved` (kind `resumed`) |
| AR5 | retire | Active; Paused | Retired | `reports.edit` | reason | `reporting.alert.rule_retired` |
| AR6 | fire | Active | Active | system (job) | dedupe key unique; cooldown rule | `reporting.alert.fired` |
Target edits need `reports.edit`, are audited with old and new value (`reporting.kpi.target_set`) and do NOT need a different approver (D8: targets are customer goals, not definitions).

### 5.5 Actions, permissions, screens (targets and alerts)
| Action | Permission | Screen and control | Audit |
|---|---|---|---|
| List targets by KPI and site; see "No target set" | `reports.view` | scr-kpi-targets: table, filters | none |
| Set or change a target (new row, effective date) | `reports.edit` | scr-kpi-targets "Set target" | `kpi.target_set` |
| Import targets and budgets CSV (template `kpi_targets`, D18) | `reports.edit` plus `imports.create` | scr-imp-catalog (platform screen) | `reporting.kpi.target_set` per row, `imports` events as today |
| See trend with target line and RAG | `reports.view` | scr-kpi-trend | none |
| Create, edit, pause, resume, retire an alert rule | `reports.edit` | scr-kpi-alerts "New alert rule", row actions | `alert.rule_saved`, `rule_retired` |
| See firings (history tab) | `reports.view` | scr-kpi-alerts History tab | none |
Validation (422): `target_value_invalid`, `target_effective_date_past`, `alert_threshold_required`, `alert_recipient_invalid` (not a user, or no source access), `alert_cooldown_out_of_range`, `alert_recipients_too_many`. 409: `alert_rule_name_taken`.
Tags: NET-NEW tables and `KpiTargetService`, `KpiAlertService`; REUSE `INotifier.NotifyAsync`, `RuleLookup`, `IAccessEvaluator`.

## 6. Aggregate - KPI snapshot - `agg-kpi-snapshot` (RPT-07, RPT-08, RPT-14; D5)

### 6.1 Fields - kpi_snapshot
| Field | Type | Constraint |
|---|---|---|
| id, org_id | uuid | composite PK |
| kpi_definition_id | uuid | composite FK |
| kpi_definition_version_id | uuid | composite FK; the version in force on `period_end` (never changed) |
| scope_kind | text | CHECK `site, all` |
| site_id | uuid null | required when `scope_kind = 'site'`, null for `all` (`ck_kpi_snapshot_scope`) |
| asset_class_id | uuid null | only for KPIs with class grain; null otherwise |
| period_kind | text | CHECK `day, week, month` (operational KPIs day; executive KPIs month; week for schedule compliance) |
| period_start, period_end | date | site-local dates (for `all` rows: organization-zone dates; a rollup derived from site rows is described in 6.3); `period_end >= period_start` |
| numerator, denominator | numeric(18,4) null | additive components (BR-RPT-30); null where not applicable |
| value | numeric(18,4) null | null with `reason_code` when not computable |
| reason_code | text null | CHECK `not_available, not_set_up, no_data, restricted`, non-null exactly when value is null |
| excluded_count | integer | default 0 (records excluded by the definition and counted) |
| not_available_count | integer | default 0 (records whose inputs were not available, for example pre-cutover parts cost) |
| computed_at | timestamptz | required; the "as of" time |
| state | text | CHECK `current, superseded` (6.2) |
| superseded_at, superseded_by | timestamptz null, uuid null | paired; composite self-reference FK |
| compute_reason | text null | required (5 to 300) when this row replaces another or is an initial manual compute; null for scheduled first computes |
| job_run_id | uuid null | the `KpiSnapshotJob` heartbeat row or the recompute request id |
Indexes: PK; `uq_kpi_snapshot_current (org_id, kpi_definition_id, scope_kind, coalesce(site_id, zero uuid), coalesce(asset_class_id, zero uuid), period_kind, period_start) WHERE state = 'current'` (idempotent per KPI, site, period); `ix_kpi_snapshot_trend (org_id, kpi_definition_id, scope_kind, site_id, period_kind, period_start DESC) WHERE state = 'current'`; `ix_kpi_snapshot_computed (org_id, computed_at)`.
Triggers: UPDATE allowed only to set `state = 'superseded'`, `superseded_at`, `superseded_by` once; `tg_reject_delete`; `tg_reject_truncate`; `tg_immutable_keys` on every other column. Grants SELECT, INSERT, UPDATE (no DELETE).
Volume (Gate 1 assumption): about 50 KPIs x up to 50 sites x 1 period a night, retained indefinitely (section 19): up to about 900 000 rows a year at the upper bound, hence the trend index.

### 6.2 State table - KPI snapshot
States: Current, Superseded. Terminal: Superseded.
| # | Transition | From | To | Who may do it | Guards | Audit event |
|---|---|---|---|---|---|---|
| SN1 | compute | (none) | Current | system (`KpiSnapshotJob`, nightly per organization, advisory lock per org, heartbeat) | idempotent: a Current row for the key exists and the source has not changed since `computed_at` > no write; the version in force on `period_end` is used; only CLOSED periods in the site zone are snapshotted (an open period is shown live) | none per row (one heartbeat row per run) |
| SN2 | recompute with a reason | Current | Superseded (a new Current row is inserted in the same unit of work) | `reports.administer` (manual: scr-kpi-trend "Recompute this period", reason required) or system (the repair pass: a late-entered record changed a closed period's inputs, reason `late_entry`) | reason; the new row carries `compute_reason`; the old row keeps `superseded_by` | `reporting.snapshot.superseded` (payload KPI, scope, period, old and new value, reason; never rows) |
Only the job writes snapshots. The repair pass (nightly) recomputes any Current snapshot whose source changed since `computed_at` for the trailing `reporting.snapshot.repair_days` days (default 7, orchestrator default) and supersedes it with reason `late_entry` (Marcus: closing an order late must not leave yesterday's number stale).

### 6.3 Behaviours
- **Live versus snapshot (RPT-07, D5).** Operational lists and the open period are computed LIVE from the `reporting.v_*` views and services; trend and heavy analytics read snapshots; each tile says which ("Live" or "As of ..."). No in-memory or output cache exists (not found by IMemoryCache, MemoryCache, OutputCache; grounding_A 3.5) and none is added: the 15 minute cache default in grounding_B RPT-07 is NOT built, because snapshots are the only store and the isolation tests then cover one store (spec-accuracy note SA-6).
- **Recompute from source.** Any snapshot can be recomputed from source rows at any time (compute functions are pure): this is the recovery path after a bug fix, and superseded rows stay as the record of what was shown.
- **Rollups and visibility (RS1).** The `all` snapshot is a rollup of every site. A viewer who does not hold the source verb at ALL sites never reads an `all` row: the service derives the rollup from the viewer's visible `site` rows by summing numerators and denominators and labels it "Your sites (n of m)". Cost KPIs: a site row is cost-gated per site; a viewer without `view_costs` at a site sees `restricted` for that site, the rollup excludes it and says so.
- **Different site time zones.** A day rollup combines each site's local day D and is labelled "site-local days".
- **Empty and first-use cases.** No snapshot yet: "No data yet, first snapshot tonight", with "Compute now" for `reports.administer` (SN2 without a prior row, reason `initial`). A month with no closed orders: value null, reason `no_data`, text "No closed work orders this month".
- **Concurrency.** Two workers: the per-org advisory lock serializes; a unique-index violation on the Current key is caught and treated as already computed (D26).

### 6.4 Actions, permissions, screens (snapshot)
| Action | Permission | Screen and control | Audit |
|---|---|---|---|
| View trend (12 periods default, rule data `reporting.trend.periods`) with target line and "definition changed" ticks | `reports.view` and source verb | scr-kpi-trend | none |
| Recompute a period with a reason | `reports.administer` | scr-kpi-trend "Recompute this period" | `snapshot.superseded` |
| Show a KPI tile | `reports.view` and source verb | scr-rpt-home, scr-rpt-ops-leader, tiles | none |
Tags: NET-NEW table; `KpiSnapshotJob` is one more line in `OrganizationJobs.RunCycleAsync` (REUSE pattern `Hosting/ReminderJobs.cs`, `IUnitOfWork.RunAsync(org, ...)`, `SystemJob(sp, kind)`); no cache.

## 7. Aggregate - Report budget - `agg-report-budget` (RPT-27; D7)
### 7.1 Fields - report_budget
| Field | Type | Constraint |
|---|---|---|
| id, org_id | uuid | composite PK |
| site_id | uuid | required, composite FK |
| period_month | date | required, the first day of the month (CHECK on `date_trunc` equality); annual figures are the sum of twelve months, shown as an annual roll-up, never stored |
| category | text | CHECK `labor, parts, external, total` (labor, parts, external match the RPT-11 cost split; `total` for a single figure; a `total` row together with a split row for the same site-month is refused, 422 `budget_total_conflict`) |
| asset_class_id | uuid null | optional |
| amount_usd | numeric(14,2) | required, >= 0 |
| note | text null | up to 300 |
| entered_by | uuid | required |
| source | text | CHECK `manual, import` |
| state | text | CHECK `active, retired` |
| retired_at, retired_by, retired_reason | | paired (clearing a budget retires the row; a retired budget reads as "not set up", never as zero) |
| row_version, created_at/by, updated_at/by | | |
Indexes: PK; `uq_report_budget_scope (org_id, site_id, period_month, category, coalesce(asset_class_id, zero uuid)) WHERE state = 'active'`; `ix_report_budget_site_month (org_id, site_id, period_month)`.
State table (Active > Retired; no reactivation: enter a new row):
| # | Transition | From | To | Who | Guards | Audit |
|---|---|---|---|---|---|---|
| BG1 | set (create or change amount) | (none); Active | Active | `reports.edit` | site visible to the caller; amount valid; `row_version`; change keeps old and new in the event | `reporting.budget.set` |
| BG2 | retire (clear) | Active | Retired | `reports.edit` | reason | `reporting.budget.set` (kind `retired`) |
Behaviours: budgets are NEVER imported from a GL (the customer-typed CSV template `kpi_targets`, D18, carries a budgets sheet; it is a typed file, not a GL feed); a site with no budget row shows "No budget set" on budget-versus-actual and the tile "Not set up" (Raymond edge case, RPT-19); budget figures are cost data: reading them needs `reports.view` and `work_orders.view_costs` at the site (RS1, conservative). Actions: set, retire on scr-rpt-budgets; permission `reports.edit` (Administrator only in the baseline, RS).

## 8. Aggregate - Saved report and share - `agg-saved-report` (RPT-01, RPT-02, RPT-22; D10, D11)
### 8.1 Fields - saved_report
| Field | Type | Constraint |
|---|---|---|
| id, org_id | uuid | composite PK |
| owner_user_id | uuid | the creator; the owner edits and retires the report |
| name | text | required 1 to 80; unique per owner among Active rows, case-insensitive on the normalized form |
| description | text null | up to 500 |
| dataset_code | text | required; must be in the code allow-list (section 11) |
| base_report_code | text null | the catalogue report this was saved from (null for builder-made) |
| spec | jsonb | required; the validated builder spec (8.3); never SQL; max 20 KB |
| spec_version | integer | the builder grammar version (starts at 1) so a grammar change can migrate old specs |
| visibility | text | CHECK `private, shared` |
| state | text | CHECK `active, retired` (8.2) |
| retired_at, retired_by, retired_reason | | paired |
| row_version, created_at/by, updated_at/by | | |
Indexes: PK; `uq_saved_report_name (org_id, owner_user_id, lower(btrim(name))) WHERE state = 'active'`; `ix_saved_report_visibility (org_id, visibility, state)`; `ix_saved_report_dataset (org_id, dataset_code)`.
Constraints: `ck_saved_report_spec_size (octet_length(spec::text) <= 20480)`; the service validates the dataset code, and a structural test checks that every `dataset_code` in seed or tests exists in the catalogue.
**report_share** (child of saved report or dashboard): id, org_id, saved_report_id null, dashboard_id null (`ck_report_share_one_target`: exactly one), share_kind CHECK `role, site`, role_id null, site_id null (`ck_report_share_kind`: only the matching column), shared_by, shared_at, removed_at. Unique `(org_id, coalesce(saved_report_id, zero uuid), coalesce(dashboard_id, zero uuid), share_kind, coalesce(role_id, zero uuid), coalesce(site_id, zero uuid)) WHERE removed_at IS NULL`. A site share means "people who hold `reports.view` with that site in scope".

### 8.2 State table - Saved report and dashboard (shared lifecycle; registry: Active > Retired)
States: Active, Retired. Terminal: Retired (a retired object is read-only history; "Copy as new" is the way back, BR-RPT-23).
| # | Transition | From | To | Who may do it | Guards | Audit event |
|---|---|---|---|---|---|---|
| SR1 | save (create) | (none) | Active | `reports.create` | dataset allowed; spec valid; name unique for the owner; the caller holds the dataset's source verb at at least one site | `reporting.report.saved` (kind `created`) |
| SR2 | edit | Active | Active | the owner (`reports.create`), or `reports.administer` for any report | `row_version`; spec re-validated | `reporting.report.saved` (kind `edited`, changed fields) |
| SR3 | share or unshare | Active | Active | the owner, or `reports.administer` | visibility `shared` needs at least one share row; roles and sites must exist; the dialog states "Viewers see only what their own access allows" | `reporting.report.shared` (kind `shared` or `unshared`, targets) |
| SR4 | retire | Active | Retired | the owner, or `reports.administer` | reason; schedules that use it: 409 `report_has_active_schedules` unless "Pause and retire" is chosen, which pauses them in the same unit of work (each audited); tiles that point at it show "This report was retired" | `reporting.report.retired` |
| SR5 | copy as new | Retired; Active | (new) Active | `reports.create` | name made unique ("Copy of ...") | `reporting.report.saved` (kind `copied`, `copied_from`) |
Dashboards use the same lifecycle with events `reporting.dashboard.saved` (create, edit, copy as kind), `reporting.dashboard.shared`, `reporting.dashboard.retired`.

### 8.3 Builder spec and translation (D10)
`spec` grammar (version 1): `{dataset, columns:[code...] (1 to 30), filters:[{column, op, value(s)}] (0 to 10), sort:[{column, dir}] (0 to 3), group_by: code | null, aggregates:[{fn: count|sum|avg, column}] (0 to 5), chart: none|bar|line|table, limit: integer}`. Operators by column type (typed): text `eq, ne, contains, starts_with, in`; number and money `eq, ne, lt, lte, gt, gte, between`; date `eq, before, after, between, last_n_days`; bool `is_true, is_false`; enum `eq, in`. One `ReportQueryBuilder` translates a validated spec into a parameterised query over a read view: it never concatenates client text, never accepts a column or operator outside the dataset catalogue, adds the `ReportAccess` site filter and cost-column omission AFTER validation, enforces the row cap and statement timeout from rule data (`reporting.query.max_rows` default 5000 rows returned to the screen, `reporting.query.timeout_seconds` default 30; orchestrator defaults, to confirm), and returns a coded error for anything else (422 `spec_unknown_column`, `spec_operator_invalid`, `spec_cost_column_denied`, `spec_too_many_columns`, `spec_group_invalid`). Group-by produces `sum` and `avg` over numeric columns only and `count` anywhere; no expressions, no joins across datasets, no formulas, no pie charts (D10, RPT-02 gap defaults). Drill-through (RPT-02): a chart bar or table group opens `scr-rpt-viewer` with the group filter applied; a row id links to the source record screen only if the caller can open it (otherwise plain text). Saved reports store a definition, never data.

### 8.4 Actions, permissions, screens (saved report)
| Action | Permission | Screen and control | Audit |
|---|---|---|---|
| Browse the catalogue, run a catalogue report | catalogue access (BR-RPT-05) and the dataset source verb | scr-rpt-catalog, scr-rpt-viewer | none |
| Compose, preview, save | `reports.create` | scr-rpt-builder "Save report" | `report.saved` |
| My reports, shared with me | `reports.view` | scr-rpt-saved tabs "Mine", "Shared with me" | none |
| Share, unshare | owner or `reports.administer` | scr-rpt-saved "Share" dialog; scr-rpt-builder "Share" | `report.shared` |
| Retire, copy | owner or `reports.administer`; `reports.create` | scr-rpt-saved row actions | `report.retired`, `report.saved` |
Tags: NET-NEW. REUSE note: `shell/table/saved-filters.ts` is person-level (grounding_A 1.3) and stays for list filters; the saved report is org-level.

## 9. Aggregate - Dashboard and tile - `agg-dashboard` (RPT-19, RPT-20, RPT-22; D11, D28)
### 9.1 Fields - dashboard
| Field | Type | Constraint |
|---|---|---|
| id, org_id | uuid | composite PK |
| kind | text | CHECK `role_default, custom, personal_copy, operations_leader` |
| owner_user_id | uuid null | null for `role_default` and `operations_leader` (organization-owned); the creator otherwise |
| role_id | uuid null | required for `role_default`; unique among Active `role_default` rows per role |
| name | text | required 1 to 80; unique per owner among Active (null owner: unique among Active organization dashboards) |
| description | text null | up to 300 |
| copied_from_id | uuid null | the role default a personal copy came from |
| layout | jsonb | `{columns: 1..4, order:[tile ids]}`; max 8 KB |
| visibility | text | CHECK `private, shared` (role defaults and the operations-leader page are `shared` by construction) |
| state | text | CHECK `active, retired` (8.2) |
| retired_at, retired_by, retired_reason | | paired |
| row_version, created_at/by, updated_at/by | | |
Indexes: PK; `uq_dashboard_role_default (org_id, role_id) WHERE kind = 'role_default' AND state = 'active'`; `uq_dashboard_owner_name (org_id, coalesce(owner_user_id, zero uuid), lower(btrim(name))) WHERE state = 'active'`; `uq_dashboard_ops_leader (org_id) WHERE kind = 'operations_leader' AND state = 'active'`.
**dashboard_tile** (child): id, org_id, dashboard_id, tile_kind CHECK `kpi, report, list, note`, kpi_definition_id null, saved_report_id null, report_code null, list_code null (a code from the list registry: "my work orders", "my qualifications", "overdue regulated items"), note_text null (up to 200, static text only), options jsonb (site, period, show_target, size; max 2 KB), position integer (>= 0), removed_at. `ck_tile_ref_matches_kind` (exactly the reference column for the kind is set). At most 12 live tiles per dashboard (rule data `reporting.dashboard.max_tiles`, default 12; Raymond: no 30-tile dashboards). Unique `(org_id, dashboard_id, position) WHERE removed_at IS NULL`. A KPI tile may only reference a seeded KPI the SAVER may view (checked on save).

### 9.2 Role defaults, the operations-leader page and Home (D11, D28)
- **Role defaults (RPT-19, Must).** One Active default per baseline role holding `reports.view` is seeded by the baseline upgrade: Administrator, Supervisor ("maintenance manager"), Planner, Technician ("my day, my work, my qualifications"), Storeroom, Read-only/Auditor (compliance). Operator and Driver and Requester hold no `reports.view`: the card Home stays. Tile lists (4 to 6 each, orchestrator default, to confirm): 9.4. An administrator edits the role default with `reports.administer` (scr-rpt-dash-edit, mode "Role default"); a person with `reports.view` may "Make my copy" (kind `personal_copy`, `copied_from_id` set) and edit it freely; a later change to the role default does not alter the copy.
- **Home (D28).** When the person holds `reports.view`, the Home route renders their role dashboard (a personal copy if one exists, else the default of their first role in the fixed order Administrator, Supervisor, Planner, Read-only/Auditor, Storeroom, Technician); the existing card page stays reachable as "Home (links)" (REUSE `HomePage`, `features/admin/users.ts:582-585`). Existing accessible names and demo selectors are kept (the Developer keeps the demo script green). A person with none of those roles keeps the card page.
- **Operations-leader page (RPT-20, Should).** A fixed Active dashboard of kind `operations_leader` (one per organization, seeded; tiles fixed by code, only the site filter is editable): backlog, overdue, schedule compliance, PM compliance, downtime and downtime cost, cost versus budget, stock value, overdue regulated items, expiring certificates ("not set up" when the source is absent), top five bad actors (live list), and safety-flagged open orders (until a Safety pack incident log exists), each by site with trend from snapshots and the "as of" label. At most 12 tiles; every tile has a one-tap definition link ("what decision does this change?"). Visible to `reports.view` holders; a tile whose data the viewer may not see is replaced by a notice (BR-RPT-27).
- **Tile states.** A tile never shows blank or zero for missing data: `Not set up` (source absent: budget, downtime rate, permit log), `Not available for your role` (cost gate), `No data this period`, `This report was retired`, `You cannot see this report`.

### 9.3 Additional guards for dashboards (lifecycle in 8.2)
| # | Transition | Extra guard |
|---|---|---|
| SR4d | retire a dashboard | `role_default` and `operations_leader` cannot be retired (409 `dashboard_protected`); schedules on the dashboard are paused with it (as SR4) |
| SR3d | share | `personal_copy` cannot be shared (422 `copy_not_shareable`: copy it as a custom dashboard first); sharing never copies data; each viewer's tiles are evaluated with the viewer's own access (RPT-22) |
| SR2d | edit a role default | `reports.administer` only; the audit event holds the before and after layout summary (tile count and refs); no layout versioning |
Retire idiom (both aggregates): `retired_at`, `retired_by`, `retired_reason` all null or all set (CHECK); Retired rows are read-only; lists hide Retired behind "Show retired".

### 9.4 Default role tiles (orchestrator default, to confirm with a practitioner; RPT-19 gap 11)
| Role | Tiles |
|---|---|
| Administrator, Supervisor | overdue work orders; backlog by status; PM compliance; schedule compliance; open data-quality items; approvals waiting (list) |
| Planner | ready and planned backlog (weeks); schedule compliance (week); planned vs reactive; PM look-ahead (list link); orders waiting for parts (list) |
| Technician | my work orders today (list); my overdue orders (list); my qualifications expiring (list, "not set up" if the organization uses none); my open requests (list). Own data only. |
| Storeroom | stockout count; fill rate; slow movers; parts below reorder point (list); receipts held (list). Own site(s). |
| Read-only/Auditor | PM compliance; inspections overdue; calibration overdue; clock breaches; certificates expiring; data-quality open |
| Operations leader (separate page) | section 9.2 |
Cost tiles (cost per asset, downtime cost, budget versus actual) are in no role default except where the role holds `view_costs` (Supervisor, Auditor, Administrator), and then on the operations-leader page only.

### 9.5 Actions, permissions, screens (dashboard)
| Action | Permission | Screen and control | Audit |
|---|---|---|---|
| Open my dashboard (Home) | `reports.view` | scr-rpt-home | none |
| Make my copy of the role default | `reports.view` | scr-rpt-home "Make my copy", scr-rpt-dash-edit | `dashboard.saved` (kind `copied`) |
| Edit tiles (add from picker: KPI, saved report, list; move; resize; remove; site and period options) | owner; `reports.administer` for role defaults | scr-rpt-dash-edit "Add tile", "Move up", "Move down", "Remove tile", "Save dashboard" | `dashboard.saved` |
| Create a custom dashboard | `reports.create` | scr-rpt-dash-list "New dashboard" | `dashboard.saved` |
| Share by role or site; unshare | owner or `reports.administer` | scr-rpt-dash-edit "Share" dialog | `dashboard.shared` |
| Retire, copy | owner or `reports.administer`; `reports.create` | scr-rpt-dash-list row actions | `dashboard.retired`, `dashboard.saved` |
| Open the operations-leader page | `reports.view` | scr-rpt-ops-leader | none |
| Open the executive summary print view | `reports.view` and `reports.export` | scr-rpt-exec-summary "Print" | `reporting.export.created` |
Tags: NET-NEW; REUSE `.ww-kpi`, `.ww-kpi-val`, `.ww-kpi-def` tile CSS (`ww.css:113-115`, used by the operator tenant detail only) and `.ww-asof`.

## 10. Aggregate - Report schedule, run claim and delivery - `agg-report-schedule` (RPT-03, RPT-21; D12, D26)
### 10.1 Fields - report_schedule
| Field | Type | Constraint |
|---|---|---|
| id, org_id | uuid | composite PK |
| name | text | required 2 to 80; unique among non-Retired per org |
| saved_report_id | uuid null | composite FK |
| dashboard_id | uuid null | composite FK; `ck_schedule_one_source` (exactly one of the two); a `personal_copy` dashboard may be scheduled only to its owner |
| kind | text | CHECK `report_delivery, executive_summary` (the second is RPT-21: monthly, on the operations-leader dashboard, `print_link` only) |
| frequency | text | CHECK `daily, weekly, monthly` |
| day_of_week | smallint null | 1 to 7, required for weekly |
| day_of_month | smallint null | 1 to 28, required for monthly unless `last_day` (no 29 to 31: month-end sensitivity, Purchasing lesson 18) |
| last_day | boolean | default false; monthly on the last day of the month |
| time_of_day | time | required, organization zone, minute resolution |
| format | text | CHECK `csv, print_link` (dashboards and the executive summary: `print_link` only; reports: either) |
| state | text | CHECK `active, paused, retired` (10.3) |
| paused_reason | text null | up to 300 |
| retired_at, retired_by, retired_reason | | paired |
| owner_user_id | uuid | the creator |
| next_run_local | timestamp | the next due instant (organization zone) computed by the service; the job claims with it |
| last_run_at | timestamptz null | |
| row_version, created_at/by, updated_at/by | | |
Indexes: PK; `ix_report_schedule_due (org_id, state, next_run_local) WHERE state = 'active'`; `ix_report_schedule_source_report (org_id, saved_report_id)`, `ix_report_schedule_source_dash (org_id, dashboard_id)`; `uq_report_schedule_name (org_id, lower(btrim(name))) WHERE state <> 'retired'`.
**report_schedule_recipient** (child): id, org_id, schedule_id, user_id (USERS only; there is no address column), added_by, added_at, removed_at, removed_reason null (CHECK `recipient_inactive, access_lost, removed_by_owner`). Unique `(org_id, schedule_id, user_id) WHERE removed_at IS NULL`; at most the rule-data cap (default 50) of live recipients.
**report_schedule_run** (child; the claim row, D26; REUSE the `reminder_log` dedupe approach, `Hosting/ReminderJobs.cs`, `uq_reminder_log_dedupe`): id, org_id, schedule_id, period_key (text: the local run date and time of day, `YYYY-MM-DDTHH:MM`), status CHECK `claimed, completed, failed`, claimed_at, finished_at null, recipient_count, delivered_count, skipped_count, error_type null (type only, never a message with data). Unique `uq_report_schedule_run_period (org_id, schedule_id, period_key)`. A retried or doubled run finds the row and does nothing; a `claimed` row older than `reporting.schedule.claim_timeout_minutes` (default 15) with no completion is reclaimable and a `failed` run is retried once in a later cycle.

### 10.2 Fields - report_delivery (append-only log: who, when, method, status, row count; never the rows)
| Field | Type | Constraint |
|---|---|---|
| id, org_id | uuid | composite PK |
| schedule_id | uuid null | null for a "Send now" (manual) delivery |
| run_id | uuid null | composite FK to the run claim |
| recipient_user_id | uuid | required |
| method | text | CHECK `in_app, email_enqueued, csv_file` (one row per method used; typically two or three rows per recipient per run) |
| status | text | CHECK `queued, recorded, skipped` (10.4) |
| skip_reason | text null | CHECK `recipient_inactive, access_lost, no_source_access, schedule_retired, source_retired, file_failed`; non-null exactly when status = skipped |
| row_count | integer null | rows in the recipient's content (never the rows) |
| content_hash | text null | SHA-256 hex of the delivered content (RPT-03 "recorded send ... content hash"); null when skipped |
| file_id | uuid null | the stored CSV through `IFileService` (retention stamped); null for in_app and email rows |
| cost_included | boolean | whether cost columns were present for THIS recipient |
| notification_id | uuid null | the in-app notification or outbox message |
| queued_at, recorded_at | timestamptz | `recorded_at` null until recorded |
Indexes: PK; `ix_report_delivery_schedule (org_id, schedule_id, queued_at DESC)`; `ix_report_delivery_recipient (org_id, recipient_user_id, queued_at DESC)`; `ix_report_delivery_purge (org_id, queued_at)` (the 400 day purge, section 19).
Triggers: UPDATE only for the status change queued > recorded or queued > skipped (with `skip_reason`, `recorded_at`, `file_id`, `content_hash`, `row_count`, `notification_id` filled once); `tg_guard_retention_delete` for the purge job only (REUSE, grounding_A 4.6), otherwise `tg_reject_delete`; `tg_reject_truncate`. Grants SELECT, INSERT, UPDATE.

### 10.3 State table - Report schedule
States: Active, Paused, Retired. Terminal: Retired.
| # | Transition | From | To | Who may do it | Guards | Audit event |
|---|---|---|---|---|---|---|
| SC1 | create | (none) | Active | `reports.create` (recipients other than the owner also need `reports.export`, BR-RPT-37) | source exists and is Active; every recipient is an active user who holds `reports.view` and the dataset source verb at at least one site (422 `schedule_recipient_invalid` lists them); format valid for the source; time valid | `reporting.schedule.created` |
| SC2 | edit (recipients, time, frequency, format) | Active; Paused | same | owner, or `reports.administer` | `row_version`; same checks as SC1; `next_run_local` recomputed | `reporting.schedule.created` with payload kind `edited` (naming limit, SA-7) |
| SC3 | pause | Active | Paused | owner, or `reports.administer`; system (the source was retired, or the owner lost `reports.view` or `reports.create`) | reason | `reporting.schedule.paused` (payload reason; actor kind human or system) |
| SC4 | resume | Paused | Active | owner, or `reports.administer` | source Active; the owner still holds `reports.view`; `next_run_local` set to the next future slot (missed runs are NOT replayed, BR-RPT-40) | `reporting.schedule.resumed` |
| SC5 | retire | Active; Paused | Retired | owner, or `reports.administer` | reason | `reporting.schedule.retired` |
D21 names created, paused, resumed, retired only; an edit is audited as `reporting.schedule.created` with payload kind `edited` (one constant, the payload kind distinguishes). No other event name is invented for schedule edits (SA-7).

### 10.4 State table - Delivery
States: Queued, Recorded, Skipped. Terminal: Recorded, Skipped.
| # | Transition | From | To | Who may do it | Guards | Audit event |
|---|---|---|---|---|---|---|
| DL1 | queue | (none) | Queued | system (`ReportScheduleJob`, one row per recipient and method, inside the schedule's own unit of work) | the run claim row exists and is `claimed`; recipient evaluated (active, access) BEFORE content is built | none (the Recorded rows carry the audit) |
| DL2 | record | Queued | Recorded | system | CSV stored (or print link created) with retention stamped; in-app notification written; email ENQUEUED through `INotifier` (a link, not an attachment); `row_count` and `content_hash` set | `reporting.delivery.recorded` (schedule, run, recipient id, method, row count, cost_included; never rows or addresses) |
| DL3 | skip | Queued | Skipped | system | recipient inactive, lost the dataset source verb or `reports.view`, source retired, schedule retired mid-run, or a file store failure; `skip_reason` set | `reporting.delivery.recorded` (payload status `skipped`, reason; one event name for both outcomes, D21) |
A Queued row older than the claim timeout with no completion is set Skipped with reason `file_failed` by the next run's recovery step and the run is marked `failed`. "Recorded" means the product recorded the delivery in the application; it never claims an email arrived (RS3).

### 10.5 Behaviours
- **Job.** `ReportScheduleJob.RunInScopeAsync(IServiceScopeFactory, org, ct)` is one more line in `OrganizationJobs.RunCycleAsync` (REUSE `Hosting/OrganizationJobs.cs:55-58` list). It selects Active schedules whose `next_run_local <= now (organization zone)`, claims `(schedule, period_key)` (unique index), and processes each schedule in its OWN unit of work and its own try and catch (REUSE `ReminderJobs.cs`, CSE-R5-19): a failing schedule is logged as organization id plus error type only and does not stop the others. A retried run delivers nothing twice (D26 test).
- **Per recipient.** For each live recipient: load the user; skip if inactive; evaluate `IAccessEvaluator.ForUserAsync(userId)` (REUSE `AccessContracts.cs:223-227`); build the content with `ReportAccess` for THAT user (their sites, their cost rights); a recipient with no source verb at any site is skipped `no_source_access`; a recipient whose access has partly shrunk gets fewer rows and the row count shows it. A recipient skipped for `access_lost` or `recipient_inactive` is also marked `removed_at` with that reason on the recipient row (the drop is logged as the delivery row and the audit event, RPT-03), and the owner is notified once.
- **Output.** CSV: written by `CsvStreamWriter` (section 15) to a file stored through `IFileService`, retention stamped; the notification carries a LINK that needs sign-in, and the download re-evaluates the recipient's access at download time (a stale link after a role change refuses with 404 or 403). Print link: a signed-in URL to `scr-rpt-viewer` or `scr-rpt-exec-summary` in print mode for that recipient. Email: ENQUEUED plain text through `INotifier` with the link; no attachment (`MailTransport` has no attachment support, grounding_A 2.6); never to an address outside the user table.
- **Empty result.** An empty report is still delivered as "No rows" with `row_count` 0; the schedule shows "Last run: 0 rows".
- **Executive summary (RPT-21).** `kind = 'executive_summary'`: monthly, on the operations-leader dashboard, `print_link` only; the print view is built from the SAME snapshot rows as the dashboard (same numbers, same as-of label); delivery rows `in_app` and `email_enqueued`; cost tiles only for recipients with `view_costs`. PARTIAL by ruling (no PDF, no outbound mail).
- **No catch-up.** A schedule that missed runs (worker down, paused) delivers the next slot only (BR-RPT-40).
- **Volume (Gate 1):** 100 schedules per tenant, up to 50 recipients each; at most `reporting.schedule.max_per_cycle` (default 20) schedules per Worker cycle.

### 10.6 Actions, permissions, screens (schedule and delivery)
| Action | Permission | Screen and control | Audit |
|---|---|---|---|
| List schedules, filter by state, see next and last run | `reports.view` (own) / `reports.administer` (all) | scr-rpt-schedules | none |
| Create, edit | `reports.create` (+ `reports.export` for other recipients) | scr-rpt-schedule-form "Save schedule" (recipient picker, frequency, time, format) | `schedule.created` |
| Pause, resume, retire | owner or `reports.administer` | scr-rpt-schedules row actions | `schedule.paused`, `resumed`, `retired` |
| "Send now" (one-off delivery to myself only) | `reports.export` | scr-rpt-schedule-form "Send now to me" | `delivery.recorded` |
| Preview what the owner would receive (row count and columns only, under the owner's own access) | owner | scr-rpt-schedule-form "Preview" | none |
| See the delivery log (who, when, method, status, row count, skip reason) | owner (own schedules) or `reports.administer`; Auditor with `reports.view` | scr-rpt-deliveries filters: schedule, recipient, status, date | none |
| Export the delivery log | `reports.export` | scr-rpt-deliveries "Export CSV" | `reporting.export.created` |
Validation: 422 `schedule_source_invalid`, `schedule_recipient_invalid`, `schedule_format_invalid`, `schedule_time_invalid`, `schedule_recipients_too_many`, `schedule_dashboard_copy_not_allowed`; 409 `schedule_name_taken`, `schedule_source_retired`; 412 conflict.
Tags: NET-NEW tables and `ReportScheduleService`, `ReportScheduleJob`; REUSE `INotifier`, `OutboxDelivery`, `IFileService`, `IAccessEvaluator.ForUserAsync`, the claim approach of `reminder_log`.

## 11. Dataset catalogue (D6, D10; the allow-list the builder, the catalogue, the API and the schedules read)
A dataset is a code constant (`DatasetCatalog`, NET-NEW) naming a read view in schema `reporting`, its source area and verb, its site column, and every column with a type and a cost flag. A column not listed is not reachable by any client text (BR-RPT-45). Views are created in M071 with `security_invoker = true` (REUSE `M011_ReportingViews.sql` pattern: RLS and caller grants apply; `REVOKE ALL FROM PUBLIC; GRANT SELECT TO ww_app`). Cost views are SEPARATE from operational views (D6) and used only through `ReportAccess`.
**Column legend:** types `text`, `int`, `num` (numeric), `usd` (money), `date` (site-local), `ts` (instant), `bool`, `enum(...)`, `ref` (id shown as a number or name, joined inside the view, so the client never joins). Flags: **[C]** cost column: absent unless `work_orders.view_costs` at the row's site (omitted, never zero); **[P]** purchasing price column: absent unless `purchasing.order` or `purchasing.approve` at the site (K250); **[PII]** personal data: never in a BI view and never in a delivered file unless the recipient holds the source area's `view` on persons (none are used in this run); **[S]** sensitive: audit or security data (not available to the builder at all).
| Code | View (M071) | Source area.verb (and site column) | Tag |
|---|---|---|---|
| ds_work_orders | `reporting.v_work_order_fact` | `work_orders.view` (`site_id`) | NET-NEW over REUSE `app.work_order`, `work_order_status_event`, `work_order_asset`, `work_order_closeout` |
| ds_work_order_costs | `reporting.v_work_order_cost_fact` | `work_orders.view` AND `work_orders.view_costs` (`site_id`); whole dataset hidden without the cost verb | NET-NEW |
| ds_work_requests | `reporting.v_work_request_fact` | `requests.view` (`site_id`) | NET-NEW over REUSE `app.work_request`, `request_status_history` |
| ds_assets | `reporting.v_asset_fact` | `assets.view` (via the location's site) | NET-NEW over REUSE `app.asset` |
| ds_downtime | `reporting.v_asset_downtime_interval` | `assets.view` (`site_id`) | NET-NEW; derived from `app.asset_status_event` source `out_of_service`, no downtime table exists (grounding_A 3.2) |
| ds_pm_cycles | `reporting.v_pm_cycle_fact` | `scheduling.view` (`site_id`) | NET-NEW over REUSE `app.pm_cycle` |
| ds_inspections | `reporting.v_inspection_fact` | `scheduling.view` (`site_id`) | NET-NEW over REUSE `app.inspection_instance` |
| ds_clock_breaches | `reporting.v_clock_fact` | `work_orders.view` (`site_id`) | NET-NEW over REUSE `app.work_order_clock` (Clocks spec) |
| ds_stock | `reporting.v_stock_value_fact` | `inventory.view` (`site_id` of the bin) | NET-NEW over REUSE `app.stock_balance`, `part_cost` |
| ds_stock_movements | `reporting.v_stock_movement_fact` | `inventory.view` (`site_id`) | NET-NEW over REUSE `app.stock_transaction` |
| ds_calibration | `reporting.v_calibration_fact` | `inventory.view` (`site_id`) | NET-NEW over REUSE `app.calibration_record` |
| ds_purchase_orders | `reporting.v_purchase_order_fact` | `purchasing.view` (`site_id` of the ship-to storeroom) | NET-NEW over REUSE `app.purchase_order`, `purchase_order_line` |
| ds_requisitions | `reporting.v_requisition_fact` | `purchasing.view` (`site_id`) | NET-NEW over REUSE `app.requisition` |
| ds_receipts | `reporting.v_receipt_fact` | `purchasing.view` (`site_id` of the order) | NET-NEW over REUSE `app.po_receipt`, `po_receipt_line` |
| ds_legal_holds | `reporting.v_legal_hold_fact` | `records.view` at ALL sites (organization-wide, sensitive, RS1) | NET-NEW over REUSE `rules.legal_hold` (Retention) |
| ds_data_quality | `reporting.v_data_quality_open` | `data_quality.view` (`site_id`) | REUSE (exists, M011), EXTENDED with age and site columns in M071 |
| ds_qualifications | `reporting.v_qualification_fact` | `qualifications.view` (`site_id` of the person's home site) | NET-NEW; table names `[U]` grounded by search only (terms: qualification, certificate expiry); if the source is absent the dataset reports `not_set_up` |
| ds_kpi_snapshots | `reporting.v_kpi_snapshot` | `reports.view` AND the KPI's own source verb per site (3.3 gate); cost KPIs need `view_costs` at the site | NET-NEW over `app.kpi_snapshot` |
Not datasets (conservative, RS): audit trail and security events (`audit.view` stays in the Audit screens and the audit packet), users, roles, API keys, notifications, legal-hold detail, anything holding addresses or phone numbers.

### 11.1 Columns (code:type; flags)
**ds_work_orders:** number:text, title:text, site:ref, location:ref, asset:ref, type:ref, priority:ref, status:enum(draft,pending_approval,approved,planned,scheduled,in_progress,on_hold,completed,closed,cancelled), closeout_level:enum(routine,breakdown,safety_critical,regulated_inspection), source:enum(request,manual,template,failed_step,pm,follow_up,import,rule,calibration), planned_work:bool, broke_into_schedule:bool, is_pm:bool, imported:bool, kpi_excluded:bool, requested_at:ts, due_date:date, first_completed_at:ts, last_closed_at:ts, age_days:int, overdue:bool (computed under the overdue rule in force), reopen_count:int, failure_occurred_at:ts, failure_time_unknown:bool, failure_mode:ref, failure_cause:ref, project:ref, assigned_to:ref (name; never an address), estimated_hours:num, safety_flag:bool.
**ds_work_order_costs:** order_number:text, site:ref, asset:ref, closed_at:ts, labor_cost:usd [C], parts_cost:usd [C] (null = not available, with `parts_cost_status`), other_cost:usd [C], total_cost:usd [C], cost_frozen_at:ts, incomplete_cost:bool, parts_cost_status:enum(known,pre_cutover,incomplete), rate_missing_count:int, planned_work:bool, source:enum(as above). Reads the FROZEN cost columns (grounding_A 3.1): the parts-cost cutover is evaluated at compute time, so an order closed before 2026-11-07 reports `pre_cutover`, never 0.
**ds_work_requests:** number:text, site:ref, category:ref, status:enum(...), source:enum(...), submitted_at:ts, triaged_at:ts, approved_at:ts, declined_reason:ref, converted_order:ref, safety_flag:bool, hours_to_approve:num.
**ds_assets:** asset_number:text, name:text, class:ref, site:ref, location:ref, status:enum(...), criticality:ref, safety_critical:bool, install_date:date, retired_at:ts, replacement_value:usd [C], purchase_cost:usd [C], has_active_pm:bool, measuring_instrument:bool, last_pm_completed_date:date.
**ds_downtime:** asset:ref, site:ref, started_at:ts, ended_at:ts (null = ongoing, counted to the period end), hours:num, source:enum(manual,out_of_service,import), planned:bool, order:ref, cause:ref, return_signed_off_by:ref (name), return_signed_off_at:ts, downtime_cost:usd [C] (hours x effective-dated `app.downtime_cost_rate`; `rate_missing` flag when no rate).
**ds_pm_cycles:** schedule:ref, asset:ref, site:ref, due_local_date:date, completed_local_date:date, outcome:enum(excluded,not_completed,completed_on_time,completed_late,...) (as stored), late_days:int, grace_days_applied:int, planned_flag:bool, regulated:bool, frozen_flag:bool, break_in_flag:bool, cancel_cause:ref, kpi_definition_version:int, hard_max_breached_at:ts.
**ds_inspections:** inspection:ref, asset:ref, site:ref, due_date:date, completed_date:date, result:enum(pass,fail,na,...), regulated:bool, overdue:bool, days_overdue:int.
**ds_clock_breaches:** order_number:text, site:ref, rule_type:enum(response,completion,...), started_at:ts, due_local_date:date, breached_at:ts, response_met_at:ts, deadline_status:enum(...), regulated:bool, counted_minutes:int.
**ds_stock:** part:ref (number and name), category:ref, site:ref, storeroom:ref, bin:ref, on_hand:num, base_unit:ref, reorder_point:num, criticality:ref, count_tier:ref, last_issue_date:date, days_since_issue:int, average_unit_cost:usd [C], stock_value:usd [C] (on_hand x average, documented, `InventoryExports.cs:94`), below_reorder:bool, expires_on:date.
**ds_stock_movements:** occurred_at:ts, kind:enum(receive,issue,return,scrap,adjust,transfer,count,...), part:ref, site:ref, bin:ref, quantity_base:num, work_order:ref, asset:ref, reason:ref, negative_override:bool, unit_cost:usd [C], line_cost:usd [C]. Reservation and issue-line facts for fill rate are exposed as `lines_requested:int`, `lines_filled_from_stock:int` on issue rows.
**ds_calibration:** instrument:ref, site:ref, last_calibrated_on:date, next_due:date, result:enum(...), days_overdue:int, never_calibrated:bool (sorted first, BR-RPT-52 and CO-R6-5).
**ds_purchase_orders:** po_number:text, vendor:ref (name only), site:ref, state:enum(draft,approved,sent,partially_received,received,closed,cancelled), created_at:ts, approved_at:ts, sent_at:ts, expected_date:date, first_received_at:ts, closed_at:ts, line_count:int, short_closed_lines:int, lead_time_days:int, on_time:bool, total_usd:usd [P], approved_total_usd:usd [P]. Line facts (part, quantity ordered, received, `unit_price_usd` [P], `amount_usd` [P]) are exposed in the same view with a `grain` filter.
**ds_requisitions:** req_number:text, site:ref, kind:enum(standard,direct), state:enum(...), submitted_at:ts, approved_at:ts, ordered_at:ts, hours_to_approve:num, total_usd:usd [P].
**ds_receipts:** receipt_number:text, po_number:text, site:ref, received_at:ts, state:enum(held,accepted,returned), over_receipt:bool, price_variance_pct:num [P], base_quantity:num.
**ds_data_quality:** kind:enum(nine kinds, `DataQualityKinds`, `Modules.Assets/DataQuality.cs:13-27`), site:ref, record:ref, opened_at:ts, age_days:int, status:enum(open,resolved,...), fix_link:text.
**ds_legal_holds:** record_type:text, record:ref (number only), placed_at:ts, placed_by:ref (name), reason_code:text (never free-text notes), released_at:ts.
**ds_qualifications:** person:ref (name), qualification:ref, site:ref, expires_on:date, days_to_expiry:int, status:enum(current,expiring,expired). [PII] note: names only.
**ds_kpi_snapshots:** kpi_code:text, kpi_name:text, version_no:int, scope:enum(site,all), site:ref, period_kind:enum(day,week,month), period_start:date, period_end:date, numerator:num, denominator:num, value:num, unit:enum(...), reason_code:enum(...), excluded_count:int, not_available_count:int, computed_at:ts. Cost KPI rows have value null with `restricted` for viewers without the cost verb at the site.

### 11.2 Cost-flag rules
- A dataset column flagged [C] or [P] is removed from the dataset schema for the caller (the column is not in the builder's column picker, not in the response, not in the CSV header, not in the print view). A saved report or schedule that lists such a column still runs for a caller without the verb: the column is simply absent (and the viewer shows "Cost columns hidden for your role", BR-RPT-33), never a zero.
- `ds_work_order_costs` is hidden entirely without the cost verb; the catalogue lists it only for callers who can use it.
- The API returns the same, and for service-account keys the cost verb is never available (D16, `MachineActions` excludes `view_costs`, grounding_A 2.4).
- Two cost rules exist on disk and both are kept (K250): `work_orders.view_costs` for stock and work-order cost; `purchasing.order` or `purchasing.approve` for requisition and purchase prices. A cross-dataset KPI that needs both (for example total cost including purchase prices) applies both gates and omits the column when either fails.

## 12. KPI catalogue with default formulas and parameters (D7; grounding_B section 5)
All formulas are "orchestrator default, to confirm with a practitioner" (RS12), stored as version 1 parameter sets, versioned, built into displayed text by the compute code. Each KPI is a ratio or sum of additive parts (BR-RPT-30), counts excluded records and counts "not available" records. Time basis: site-local periods unless stated. Columns: code | name | unit and direction | grain | default formula (numerator / denominator) | version 1 parameters (type, default) | excluded and counted | datasets | cost? | req.
### 12.1 Work (RPT-09)
| Code | Name | Unit, dir | Grain | Default formula | Parameters (default) | Excluded and counted | Dataset | Cost | Req |
|---|---|---|---|---|---|---|---|---|---|
| wo.backlog_open | Open work orders | count, lower | site, status, age bucket | count of orders with status not in completed, closed, cancelled, as of period end | age_buckets_days int[] (7,30,90) | drafts excluded; imported and kpi_excluded excluded and counted | ds_work_orders | no | RPT-09 |
| wo.backlog_weeks | Ready and planned backlog (weeks) | ratio, lower | site | estimated hours of orders in status approved, planned, scheduled / mean weekly hours completed over the last N weeks | trailing_weeks int (8) | orders with no estimate counted as `not_available` | ds_work_orders | no | RPT-09 |
| wo.aging | Work order aging | days, lower | site, priority | mean age in days of open orders (numerator sum of ages, denominator count) | none | as wo.backlog_open | ds_work_orders | no | RPT-09 |
| wo.overdue_count | Overdue work orders | count, lower | site | orders open with `due_date + grace_days` before the site's today | grace_days int (0), overdue_basis enum(due_date) | orders with no due date counted as `no_due_date`, excluded | ds_work_orders | no | RPT-09, RPT-13 |
| wo.cycle_time | Cycle time by priority | hours, lower | priority | sum of (completed_at - requested_at) hours / orders completed in period | clock enum(calendar, working) (calendar) | requests never converted excluded; late-entry events use occurred_at | ds_work_orders, ds_work_requests | no | RPT-09 |
| wo.response_met | Response vs priority target | percent, higher | priority | orders whose `response_met_at` is not after the response deadline / orders with a response clock | none | orders without a clock excluded and counted | ds_clock_breaches | no | RPT-09 |
| wo.schedule_compliance | Schedule compliance | percent, higher | site, week | basis `count`: scheduled orders completed in their scheduled week / orders scheduled for the week; basis `hours`: scheduled hours completed / scheduled hours | basis enum(count, hours) (count) | orders moved by freeze rules excluded and counted; break-ins counted separately | ds_work_orders | no | RPT-09, RPT-13 |
| pm.compliance | PM compliance | percent, higher | site, asset class | PM cycles completed by due date plus the grace in force / PM cycles due in period (existing `pm_cycle` outcome and PM KPI definition, section 4.4) | pm_kpi_definition_version int (current), floating_label enum(fixed, floating) (shown) | cancelled and consolidated counted separately; suspended and skipped excluded and counted | ds_pm_cycles | no | RPT-09 |
| wo.planned_pct | Planned work | percent, higher | site | orders completed with `planned_work` / orders completed | none | as wo.cycle_time | ds_work_orders | no | RPT-09 |
| wo.reactive_pct | Reactive work | percent, lower | site | orders completed with `broke_into_schedule` or closeout_level breakdown / orders completed | none | as above | ds_work_orders | no | RPT-09 |
| wo.proactive_pct | Proactive work (definition to confirm) | percent, higher | site | completed orders with source in pm, calibration, follow_up and planned / orders completed | sources text[] (pm, calibration, follow_up) | as above | ds_work_orders | no | RPT-09 |
| wo.reopen_rate | Reopen rate | percent, lower | site | orders reopened in period (reopen_count increased) / orders closed in period | none | as above | ds_work_orders | no | RPT-09 |
| wo.first_time_completion | First-time completion | percent, higher | site | orders completed once and never reopened within `window_days` / orders completed | window_days int (30) | orders still within the window shown as pending, counted | ds_work_orders | no | RPT-09 |
| wo.request_volume | Request volume | count, none | site, category | requests submitted in period | none | spam excluded, counted | ds_work_requests | no | RPT-09 |
| wo.request_approval_time | Request approval time | hours, lower | site | sum of (approved_at - submitted_at) hours / requests approved | none | declined requests listed under decline reasons | ds_work_requests | no | RPT-09 |
| wo.decline_reasons | Decline reasons | count, none | site, reason | requests declined, by reason | none | - | ds_work_requests | no | RPT-09 |
| wo.labor_utilization | Labor utilization | percent, higher | site | booked hours (`time_entry`) / available hours from the planning availability (REUSE Planning spec, `[U]` search terms: availability, calendar) | none | people with no availability set excluded, counted | ds_work_orders | no | RPT-09 |
### 12.2 Asset and reliability (RPT-10)
| Code | Name | Unit, dir | Grain | Default formula | Parameters (default) | Excluded and counted | Dataset | Cost | Req |
|---|---|---|---|---|---|---|---|---|---|
| asset.downtime_hours | Downtime | hours, lower | site, asset, class | sum of overlap hours of downtime intervals with the period | include_planned bool (false) | planned downtime and imported records excluded and counted | ds_downtime | no | RPT-10 |
| asset.availability_pct | Availability | percent, higher | site, asset, class | (scheduled hours - downtime hours) / scheduled hours | scheduled_basis enum(calendar_24x7) (calendar_24x7) | assets not in service during the period excluded | ds_downtime, ds_assets | no | RPT-10 |
| asset.mttr_hours | MTTR | hours, lower | site, asset, class | total repair hours (closeout `completed_at` minus failure_occurred_at; for requests with no failure time, request received) / breakdown orders | none | unknown failure time excluded and counted (`failure_time_unknown`) | ds_work_orders | no | RPT-10 |
| asset.mtbf_hours | MTBF | hours, higher | asset, class | operating hours (in-service hours minus downtime) / failure count (breakdown orders) | min_failures int (2) | assets with fewer failures than `min_failures` show "Not enough failures"; planned downtime excluded and counted | ds_downtime, ds_work_orders | no | RPT-10 |
| asset.failures_by_mode | Failures by mode and cause | count, none | site, mode, cause | breakdown orders by failure code | none | orders without a code counted as "No code" | ds_work_orders | no | RPT-10 |
| asset.bad_actors | Bad actors | count, lower | site | the top N assets by `rank_by` (live list, not snapshotted) | top_n int (5), rank_by enum(downtime, failures, cost) (downtime), window_days int (365) | cost ranking only with the cost gate | ds_downtime, ds_work_orders | when rank_by = cost | RPT-10, RPT-20 |
| asset.out_of_service_hours | Out-of-service duration | hours, lower | site, asset | hours between out-of-service and return-to-service | none | open episodes counted to period end and flagged ongoing | ds_downtime | no | RPT-10 |
| pm.effectiveness | PM effectiveness | percent, higher | site, class | PM completions with no breakdown order on the same asset within `window_days` / PM completions | window_days int (30) | assets with no completions excluded | ds_pm_cycles, ds_work_orders | no | RPT-10 |
| pm.coverage_critical | PM coverage on critical assets | percent, higher | site | critical assets with an Active PM schedule / critical assets | critical_levels ref[] (the criticality values marked critical in configuration) | retired assets excluded | ds_assets | no | RPT-10 |
### 12.3 Cost (RPT-11) - every KPI here is `needs_cost`; they read the FROZEN cost columns and never treat null as 0
| Code | Name | Unit, dir | Grain | Default formula | Parameters (default) | Excluded and counted | Dataset | Req |
|---|---|---|---|---|---|---|---|---|
| cost.by_type | Cost by labor, parts, external | usd, none | site, type | sum of labor, parts, other cost of orders closed in period | none | orders closed before the parts-cost cutover: parts not available, counted (`pre_cutover`); incomplete-cost orders counted | ds_work_order_costs | RPT-11 |
| cost.per_wo | Cost per work order | usd, lower | site, type | sum of total cost / orders closed | none | as above | ds_work_order_costs | RPT-11 |
| cost.planned_vs_reactive | Planned vs reactive cost | usd, none | site | cost of planned orders and of reactive orders, side by side | none | as above | ds_work_order_costs | RPT-11 |
| cost.per_asset | Total cost per asset | usd, lower | asset, class, site | sum of frozen order costs of the asset in the window | window_months int (12) | pre-cutover parts counted, never zero | ds_work_order_costs | RPT-10, RPT-11 |
| cost.downtime | Downtime cost | usd, lower | site, asset | downtime hours x effective-dated `app.downtime_cost_rate` (REUSE AST-29, `CostOfOwnership.cs`); with `rate_source = flat`, hours x flat rate | rate_source enum(asset_rate, flat) (asset_rate), flat_usd_per_hour num (null) | intervals with no rate: `not_set_up`, counted | ds_downtime | RPT-20 |
| cost.budget_vs_actual | Budget vs actual | usd and percent | site, category, month | actual cost of the category / budget of the site-month (`report_budget`) | none | site with no budget: `not_set_up` | ds_work_order_costs, report_budget | RPT-27, RPT-11 |
| cost.pct_of_rav | Maintenance cost % of replacement value | percent, lower | site | trailing 12 months cost / sum of replacement value of in-service assets | window_months int (12) | assets with no replacement value excluded and counted | ds_work_order_costs, ds_assets | RPT-11 |
### 12.4 Inventory and purchasing (RPT-12)
| Code | Name | Unit, dir | Grain | Default formula | Parameters (default) | Excluded and counted | Dataset | Cost | Req |
|---|---|---|---|---|---|---|---|---|---|
| inv.stock_value | Stock value | usd, none | site, storeroom | sum of on_hand x average unit cost (average-based, documented; the ledger-sum differs after scrap returns, CO-R6-1) | none | parts with no cost counted | ds_stock | yes | RPT-12 |
| inv.turns | Inventory turns | ratio, higher | site | issues at cost in the period annualised / average stock value of the period (average of snapshots) | annualise bool (true) | periods with fewer than 2 stock snapshots: `not_available` | ds_stock_movements, ds_stock | yes | RPT-12 |
| inv.stockout_count | Stockouts | count, lower | site | issue requests that found zero available | none | - | ds_stock_movements | no | RPT-12 |
| inv.stockout_rate | Stockout rate | percent, lower | site | stockout events / issue requests | none | - | ds_stock_movements | no | RPT-12 |
| inv.fill_rate | Fill rate | percent, higher | site | issue lines fully satisfied from stock / issue lines | none | direct purchase lines excluded and counted | ds_stock_movements | no | RPT-12 |
| inv.parts_available_at_start | Parts available at work order start | percent, higher | site | orders whose reserved parts were available at start / orders with parts | none | orders with no parts excluded | ds_work_orders, ds_stock | no | RPT-12 (INV-16) |
| inv.stock_pct_of_rav | Stock value % of replacement value | percent, none | site | stock value / replacement value of in-service assets | none | as inv.stock_value | ds_stock, ds_assets | yes | RPT-12 |
| inv.slow_movers | Slow movers | count, lower | site | parts with stock on hand and no issue in `no_issue_days` days (also the value, cost-gated) | no_issue_days int (180) | parts created within the window excluded | ds_stock | value only | RPT-12 |
| inv.count_accuracy | Cycle-count accuracy | percent, higher | site | count lines within tolerance / count lines | none | recounts counted once | ds_stock_movements | no | RPT-12 (INV-28) |
| po.cycle_time | Purchase order cycle time | days, lower | site | sum of (closed_at - created_at) days / orders closed | none | cancelled excluded and counted | ds_purchase_orders | no | RPT-12 |
| vendor.lead_time_performance | Vendor lead-time performance | percent, higher | site, vendor | order lines received by expected date / lines received | grace_days int (0) | lines short-closed counted | ds_purchase_orders, ds_receipts | no | RPT-12 |
### 12.5 Data quality and compliance (RPT-18, RPT-15)
| Code | Name | Unit, dir | Grain | Default formula | Parameters (default) | Excluded and counted | Dataset | Req |
|---|---|---|---|---|---|---|---|---|
| dq.open_by_kind | Open data-quality items | count, lower | site, kind | open `data_quality_item` rows by the nine kinds | none | - | ds_data_quality | RPT-18 |
| dq.required_fields_pct | Closed orders meeting required fields | percent, higher | site | closed orders with the closeout form's required fields complete and no placeholder note / closed orders | placeholders text[] (done, n/a, na, none, ok, test, -, ., x) | where WOM-46 guardrails are absent the card says so (not full marks) | ds_work_orders | RPT-18 |
| cmp.inspections_overdue | Regulated inspections overdue | count, lower | site | regulated inspections past due | none | - | ds_inspections | RPT-15 |
| cmp.calibration_overdue | Calibration overdue | count, lower | site | instruments past `next_due`, never-calibrated first | none | - | ds_calibration | RPT-15 |
| cmp.certificates_expiring | Certificates and qualifications expiring | count, lower | site | expiring within `windows_days` days | windows_days int[] (30, 60, 90) | source absent: `not_set_up` | ds_qualifications | RPT-15 |
| cmp.clock_breaches | Clock breaches | count, lower | site | orders with a breached clock in period | none | - | ds_clock_breaches | RPT-15 |
That is 17 + 9 + 7 + 11 + 6 = 50 KPI definitions. (12.3 has 7, 12.4 has 11, 12.5 has 6, 12.1 has 17, 12.2 has 9.)
### 12.6 Rules that apply to every KPI
- **Mixed rules (RPT-09 point 6).** One KPI version applies to the whole organization at a time, so a rollup never mixes rules in one period. A trend that crosses a version change is labelled "definition changed" at the boundary (a spec simplification of the "mixed rules" label, SA-4).
- **Planned versus reactive** uses `planned_work` and `broke_into_schedule` as written on the order; no second derivation.
- **Downtime** uses one record per interval with a source (manual, out_of_service, import); KPIs read only those intervals (RPT-10).
- **Imported and `kpi_excluded` orders** follow 4.4.

## 13. Report catalogue (RPT-01; D10) - 30 standard reports, defined in code
`ReportDefinition` (NET-NEW, `Wrenchwell.Modules.Reporting`): code, title, family, one-paragraph description and definition link, dataset, columns (type, cost flag from the dataset), filters (typed), default sort, source area and verb, linked KPI code (if any), print template id. RPT-01 states no minimum count; the default of 2 to 4 per area, about 24 to 30 reports, is taken (grounding_B). The catalogue lists only reports the caller may open (dataset verb held at any site); a report whose dataset is hidden for the caller does not appear. No tier or pack flag hides a report (RPT-06). Every report has a "Definition" link to the KPI card or the report description (DG2).
| Code | Title | Family | Dataset | Default columns (sort) | Cost | KPI link |
|---|---|---|---|---|---|---|
| RW-WO-01 | Open work orders by status and age | work | ds_work_orders | number, title, site, asset, status, priority, due_date, age_days (age desc) | no | wo.backlog_open |
| RW-WO-02 | Overdue work orders | work | ds_work_orders | number, site, asset, due_date, days overdue, assigned_to (due_date asc) | no | wo.overdue_count |
| RW-WO-03 | Completed work orders and cycle time | work | ds_work_orders | number, type, priority, requested_at, last_closed_at, cycle hours (closed desc) | no | wo.cycle_time |
| RW-WO-04 | Work requests: intake and declines | work | ds_work_requests | number, site, category, status, submitted_at, hours_to_approve, declined_reason | no | wo.request_volume |
| RW-PM-01 | PM compliance by site and asset class | pm | ds_pm_cycles | site, asset class, due, completed, outcome, late_days (site, due) | no | pm.compliance |
| RW-PM-02 | PM cycles late or missed | pm | ds_pm_cycles | schedule, asset, due, outcome, late_days, cancel_cause (late_days desc) | no | pm.compliance |
| RW-PM-03 | Planned versus reactive work | pm | ds_work_orders | site, planned count, reactive count, share (site) | no | wo.planned_pct |
| RW-AS-01 | Downtime by asset | assets | ds_downtime | asset, site, started_at, ended_at, hours, source (hours desc) | cost column optional [C] | asset.downtime_hours |
| RW-AS-02 | Bad actors (top assets) | assets | ds_downtime, ds_work_orders | asset, downtime hours, failures, (cost [C]) (rank) | rank by cost needs the verb | asset.bad_actors |
| RW-AS-03 | Failures by mode and cause, MTTR and MTBF | assets | ds_work_orders | mode, cause, failures, MTTR, MTBF (failures desc) | no | asset.mttr_hours |
| RW-PT-01 | Stock on hand and value | parts | ds_stock | part, storeroom, bin, on_hand, average cost [C], value [C] (part) | yes [C] columns optional | inv.stock_value |
| RW-PT-02 | Parts below reorder point | parts | ds_stock | part, site, on_hand, reorder_point, on order (below first) | no | inv.stockout_count |
| RW-PT-03 | Slow movers and turns | parts | ds_stock | part, last_issue_date, days_since_issue, value [C] (days desc) | value [C] optional | inv.slow_movers |
| RW-PT-04 | Stock movements | parts | ds_stock_movements | occurred_at, kind, part, bin, quantity, work_order, reason (newest) | unit cost [C] optional | inv.fill_rate |
| RW-PU-01 | Open purchase orders and backorders | purchasing | ds_purchase_orders | po_number, vendor, state, expected_date, lines open, total [P] (expected) | [P] optional | po.cycle_time |
| RW-PU-02 | Vendor lead-time performance | purchasing | ds_purchase_orders, ds_receipts | vendor, orders, on time, avg lead days (on-time asc) | no | vendor.lead_time_performance |
| RW-PU-03 | Held receipts and price variance | purchasing | ds_receipts | receipt, po, received_at, state, over_receipt, variance % [P] | [P] optional | - |
| RW-CO-01 | Cost by order and type | cost | ds_work_order_costs | order, site, asset, labor, parts, other, total (closed desc) | all [C]; dataset hidden without the verb | cost.by_type |
| RW-CO-02 | Total cost per asset | cost | ds_work_order_costs | asset, class, site, total, pre-cutover orders counted | all [C] | cost.per_asset |
| RW-CO-03 | Budget versus actual | cost | ds_work_order_costs, report_budget | site, category, month, budget, actual, variance | all [C] | cost.budget_vs_actual |
| RW-CM-01 | Regulated inspections due and overdue | compliance | ds_inspections | inspection, asset, site, due, days overdue (due asc) | no | cmp.inspections_overdue |
| RW-CM-02 | Calibration due and overdue | compliance | ds_calibration | instrument, site, last, next_due, days_overdue (never-calibrated first, then next_due) | no | cmp.calibration_overdue |
| RW-CM-03 | Clock breaches | compliance | ds_clock_breaches | order, site, rule_type, due, breached_at, status (breached desc) | no | cmp.clock_breaches |
| RW-CM-04 | Certificate and qualification expiries | compliance | ds_qualifications | person, qualification, site, expires_on, days_to_expiry (expiry asc) | no | cmp.certificates_expiring |
| RW-CM-05 | Out-of-service log with return-to-service | compliance | ds_downtime | asset, site, started_at, ended_at, hours, return_signed_off_by, return_signed_off_at (started desc) | no | asset.out_of_service_hours |
| RW-CM-06 | Permit log | compliance | none yet | shows "Not set up: permits belong to the Safety pack" (PARTIAL by ruling, RPT-15) | no | - |
| RW-CM-07 | Records on legal hold | compliance | ds_legal_holds | record type, record, hold placed, by (reference only), reason | no | - |
| RW-DQ-01 | Open data-quality items | data_quality | ds_data_quality | kind, site, record, opened_at, age_days, fix link (age desc) | no | dq.open_by_kind |
| RW-DQ-02 | Closed orders with placeholder or incomplete notes | data_quality | ds_work_orders | number, site, closed, missing fields, placeholder note flag | no | dq.required_fields_pct |
| RW-KP-01 | KPI values and history | kpi | ds_kpi_snapshots | kpi, version, site, period, value, target, status, as_of (period desc) | cost KPIs `restricted` without the verb | all |
Reports are code, so adding one is a product change with a test (each report: runs on an empty dataset, runs with site-limited caller, cost columns absent for a caller without the verb, CSV header equals the column list). The catalogue count (30) is asserted by a structural test against the section above.

## 14. Compliance reports, data-quality dashboard and the audit packet (RPT-15, RPT-18, RPT-17; D14, D15)
### 14.1 Compliance reports (RPT-15)
RW-CM-01 to RW-CM-07 are catalogue reports over existing records. The PM compliance percentage is computed under the KPI version in force (`pm.compliance`); the existing screen `scr-pm-compliance` (`features/scheduling/pm-compliance.ts`, header "No percentage is computed here (Run 6)") gets the computed percentage and links to RW-PM-01 (an edit to an existing screen, section 20.4). Permit log and legal hold: the permit log needs the Safety pack and shows "Not set up" (PARTIAL by ruling, listed in the traceability table); the legal-hold list reads `rules.legal_hold` through `ds_legal_holds` (REUSE `Modules.Retention`, `rules.legal_hold`; source `records.view` at ALL sites, RS: legal holds are organization-wide and sensitive). These reports are record-keeping aids; no compliance claim is made and no regulatory number is in code (stack-rules 17).

### 14.2 Data-quality dashboard and report (RPT-18, D15, S)
`scr-rpt-dq` shows counts by kind, site and age with a trend from `dq.open_by_kind` snapshots and the placeholder and required-fields measure `dq.required_fields_pct`, each count linking to the fixing screen (REUSE `assets.routes.ts:20` data-quality list, record screens). No new data-quality kinds are added; the nine kinds of `DataQualityKinds` are shown. The placeholder list is a KPI version parameter (`placeholders`, an admin-editable list, default done, n/a, na, none, ok, test, -, ., x) and so follows the draft and approve path; a placeholder note does not count as complete. Where WOM-46 guardrails are absent, the measure says "Guardrail not set up" rather than reporting full marks (RPT-18). A viewer sees only items at the sites where they hold `data_quality.view`.

### 14.3 Audit packet (RPT-17, D14; PARTIAL: no PDF)
The packet is EXTENDED from audit-trail only (`ExportService.AuditPacketAsync`, `Modules.Exports/ExportService.cs:218-229`, kind `ExportKinds.AuditPacket`, route `RecordsEndpoints.cs:106-108`) to a core-record packet for ONE work order, asset or PM schedule (vehicle and permit packets belong to the Fleet and Safety packs, Should).
- **Who.** `records.export` on ALL sites (REUSE `ExportService.cs:62-70`) AND the record visible to the requester (a record outside the requester's sites answers 404) AND `reports.export`. Costs appear only if the requester also holds `work_orders.view_costs` at the record's site; internal comments only with `comments.view_internal`.
- **Contents (a ZIP, built by a queued job, kind `audit_packet`, `X-Client-Operation-Id` idempotent):** `index.html` (a printable readable view: the record, history, comments, attachments list, closeout and audit trail, with the as-of label and the requester's name and the packet number), `data/record.json`, `data/history.csv`, `data/comments.csv`, `data/closeout.json`, `data/audit-trail.json` (the existing writer), `attachments/<sanitized name>` (the files through `IFileService`, content-type safe names, each with its SHA-256 in `manifest.json`), `manifest.json` (file list, sizes, hashes, row counts, generated_at, requester), `README.txt` (states: no PDF, readable HTML, how to verify the hashes). CSV and JSON use `CsvStreamWriter` neutralisation.
- **Timing.** The one-minute target (RPT-17 AC) applies to a core-record packet of typical size: the TEST RECORD is one work order with 20 history events and 5 attachments of up to 5 MB (addendum D14; grounding_B proposed 200 history rows, 50 audit rows and 10 attachments: the addendum value is binding, the larger record is a stretch test that must finish in a time the Developer reports, SA-9). A packet above `reporting.packet.max_total_mb` (default 200) refuses 422 `packet_too_large` with the largest attachments named and offers "Without attachments". Job lifecycle uses the existing `background_job_record` states (queued, running, succeeded, failed) shown on `scr-rpt-packet`; the finished file is delivered to the REQUESTER only (stored file with retention stamped, link in an in-app notification, sign-in and access re-checked at download).
- **Audit.** `reporting.packet.created` (record type and id, file count, size, cost flag; never contents). Packets are retained as files under the retention stamp of the Records area; legal hold respected.
Tags: PARTIAL REUSE `AuditPacketAsync`; NET-NEW record packet builder, screen `scr-rpt-packet`.

## 15. Export, streaming and print (RPT-23; D13; CO-R6-6; CSE-R5-20, CSE-R5-48)
### 15.1 One writer
`CsvStreamWriter` (NET-NEW, `Wrenchwell.Modules.Reporting`; extends REUSE `SharedKernel/CsvText.cs`, `Cell` :38-56, `Write` :58-66) writes rows to the response stream in batches: no `ToListAsync` of the whole set, no `StringBuilder` of the whole file, no whole-file `byte[]`. UTF-8 with BOM and CRLF as today; header row first; numbers and dates invariant (dates `yyyy-MM-dd`, instants `yyyy-MM-ddTHH:mm:ssZ`). Each cell is neutralised by `CsvText` (section 15.3). Reading uses ONE repeatable-read snapshot transaction with keyset paging on a stable key in batches of `reporting.export.batch_rows` (default 1000), so rows do not shift between batches.
### 15.2 The cap is checked BEFORE the first byte
The row count (a `COUNT` in the same snapshot, with the same `ReportAccess` filter) is compared with rule data `reporting.export` `max_rows` (default 50000, orchestrator default, to confirm; REUSE the cap pattern `InventoryExportCap.EnsureAsync`, `InventoryExports.cs:164-175`, seed keys beside `inventory.export` and `purchasing.export`, `system-seed.json:~497-501`). Above the cap: 422 `export_too_large` with `{rowCount, maxRows}`, nothing written, no export event for a refused export, and the message tells the user to narrow the filter. This closes the old finding where a negative-override export had no cap and calibration and count exports materialised before the cap.
Above `reporting.export` `queue_over_rows` (default 10000) the export is queued as a background job (`report_export`, `X-Client-Operation-Id`), written to a temp file, finalised and stored through `IFileService` for the REQUESTER only, with an in-app notification and a link (recorded in `background_job_record`, REUSE `ExportService.cs:232-246`; `OrganizationJobs.cs:109-111` gains the kind). At or below it the stream is synchronous. A stream that fails mid-way aborts the connection (a truncated file is never presented as complete; the queued path writes to a temp file and only a finished file is stored).
Export needs `reports.export` PLUS the source area's `export` or `view` verb at the site (conservative: the stricter of the two where both exist, RS5) and the cost gates of section 11.2. Planning CSV (`Scheduling/PlanningPrint.cs:61`, truncates with `X-Export-Notice`) is a separate Run 4 behaviour and is NOT changed here (it is a print aid with its own rule); the difference is listed (SA-5).
### 15.3 Neutralisation (CSE-R5-48)
`CsvText.Neutralise` is widened (REUSE `CsvText.cs:19`, `StartsWithQuotesThenTrigger` :74-79): a leading line feed; whitespace (space, tab, CR, LF, NBSP) before a trigger; and the full-width forms of `=`, `+`, `-`, `@` (U+FF1D, U+FF0B, U+FF0D, U+FF20) now prefix one apostrophe. `Restore` stays EXACT: it removes exactly one apostrophe that `Neutralise` added and nothing else (round-trip property test over a generated corpus, including a value that legitimately starts with an apostrophe). Numbers, dates and Guids are never neutralised. The import side (`Imports/Csv.cs`) delegates to the same functions, so an export re-imports unchanged.
### 15.4 Migration of existing exports (CO-R6-6)
Migrated to the writer in R3: inventory parts, stock, ledger (`InventoryExports.cs:26, 68, 104`), count sheet (`CountService.cs:457`), calibration (`CalibrationService.cs:135`), negative-override (`/inventory/reports/negative-overrides.csv`), purchasing vendors, orders, requisitions, receipts (`PurchasingExports.cs`), work order and request exports (`Work/WorkExports.cs:26,58`, listed for the Developer to confirm they use the same gate). The dead `LowStockAsync` (a notice method with no caller, `Modules.Purchasing/PurchasingNotices.cs:62-79`, read) is deleted, with its notification-type constant if nothing else references it. Each migrated export keeps its route, permission, column list and file name; the regression tests (existing export tests) stay green (sibling case).
### 15.5 Print view (PARTIAL for PDF)
Every report and dashboard has a "Print view" (`/reports/viewer/:code?print=1`): an HTML page with the print stylesheet (REUSE `ww.css:288,515` `@media print`, `window.print` pattern of `po-print.ts`), the report title, filters, the as-of label, the requester name, the page limit `reporting.print.max_rows` (default 2000 rows; beyond it a notice "Print view shows the first 2000 rows; export CSV for all") and no controls. It states no PDF and no email anywhere; the browser's own Save as PDF is the user's tool. Print is audited as an export (`reporting.export.created`, kind `print`).
### 15.6 Audit of an export
One `reporting.export.created` event per export (report code or dataset, filter summary, row count, sites scope `all` or `export sites`, cost flag, format `csv`, `print`, `queued`; never rows), written AFTER the stream is committed in the same unit of work for synchronous exports (REUSE `InventoryExports.cs:146-147` payload pattern; entity type `export`).

## 16. Roles and permissions (D2, RS1; EXACT)
Area `reports`, six verbs: `view`, `create`, `edit`, `approve`, `export`, `administer`. All are classic verbs (`Actions.All`), so there is NO widening of the `permission_action_check` CHECK (the verb set of `M059_InventoryCore.sql:73-78` already holds them) and no verb migration. The area is registered in all four places by the Developer in R1: (1) `Areas.Reports` and `AreaActions` in `Modules.Access.Contracts/AccessContracts.cs`; (2) `system-seed.json` `permission_areas`, `area_actions`, `sensitive_actions` (`approve` and `export` are sensitive); (3) `TenantProvisioning` `Definitions`, `AllAreas()` (:71-74); (4) `TenantProvisioning.UpgradeAreas` (:84) so existing organizations receive the area; plus the frontend keys (`needs('reports.view')`, `Session.can`). Every endpoint carries `.Requires(Areas.Reports, Actions.X)` (`EndpointMetadataTests`). The `reports` area is NOT in `HumanOnlyAreas`; service-account scopes are `reports.view` and `reports.export` (both machine actions) and never include `view_costs` (D16).
| Role | view | create | edit | approve | export | administer |
|---|---|---|---|---|---|---|
| ADM Administrator | yes | yes | yes | yes | yes | yes |
| PLN Planner | yes | yes | no | no | no | no |
| SUP Supervisor | yes | yes | no | no | yes | no |
| TEC Technician | yes (own dashboard only) | no | no | no | no | no |
| AUD Read-only/Auditor | yes | no | no | no | yes | no |
| OPR Operator and Driver | no | no | no | no | no | no |
| STR Storeroom | yes (own dashboard only) | no | no | no | no | no |
| REQ Requester | no | no | no | no | no | no |
Notes (RS: the stricter option is built everywhere):
1. **Necessary, not sufficient (BR-RPT-01).** Every report row, tile, export, delivery and API read ALSO needs the dataset's source verb at the row's site (section 11). A Planner with `reports.view` sees work and PM datasets because the baseline Planner holds those source verbs, and sees no purchasing or cost data because it holds neither.
2. **"Own dashboard only" (Technician, Storeroom) is built as the catalogue-access rule (BR-RPT-05):** the report catalogue, viewer, builder, saved reports, KPI library, targets and trend screens need `reports.view` AND at least one of `create`, `export`, `approve`, `administer`; a holder of `reports.view` alone gets the role dashboard (and Home) only, with own-data tiles. This reads addendum D2 "view (own dashboard only)" without a new mechanism or a new verb (SA-8).
3. **Cost.** `work_orders.view_costs` is held by Administrator, Supervisor and Read-only/Auditor (grounding_A 4.2); Planner, Technician and Storeroom see no cost column, no cost KPI value and no cost tile ("Not available for your role"). Purchasing prices need `purchasing.order` or `purchasing.approve`.
4. **Different person.** KPI approval needs `reports.approve` and a different person than the drafter; in a one-administrator tenant the Administrator drafts and a second holder of `reports.approve` (the tenant may grant the verb to a Supervisor through the roles screen) approves; no small-site exception (RS2). Until then a draft waits and the old version stays in force.
5. **Edits.** Targets, alerts and budgets need `reports.edit` (Administrator only in the baseline); a tenant may grant it to a Supervisor.
6. **Role defaults and sharing.** Editing a role default dashboard needs `reports.administer`. A person edits and retires only their own saved reports and dashboards with `reports.create`.
7. **No tier gating (RPT-06).** No plan, pack or edition flag appears in any permission or catalogue code path; a structural test searches the module for `pack_switch`, `edition` and `plan` references.
8. **Auditor.** Auditor holds `reports.view` and `reports.export` plus `view_costs` and the audit area: it can run catalogue reports, see delivery logs and export; it cannot build, share, schedule or edit.
9. **Hosted operator.** No platform operator permission reads report data (OperatorBoundaryTests, BR-RPT-03).
### 16.1 Capability matrix (what each baseline role can do; all rows also need the source verb)
| Capability | ADM | PLN | SUP | TEC | AUD | OPR | STR | REQ |
|---|---|---|---|---|---|---|---|---|
| Home role dashboard | yes | yes | yes | yes | yes | no | yes | no |
| Catalogue, viewer, KPI library (read) | yes | yes | yes | no | yes | no | no | no |
| Builder, save and share a report, custom dashboard | yes | yes | yes | no | no | no | no | no |
| Export CSV or print view | yes | no | yes | no | yes | no | no | no |
| Create a schedule (to self) | yes | yes | yes | no | no | no | no | no |
| Schedule to other recipients | yes | no | yes | no | no | no | no | no |
| Delivery log (own schedules) | yes | yes | yes | no | yes (read all) | no | no | no |
| Draft a KPI version, set targets, alerts, budgets | yes | no | no | no | no | no | no | no |
| Approve a KPI version (different person) | yes | no | no | no | no | no | no | no |
| Edit role default dashboard, recompute snapshot, all schedules | yes | no | no | no | no | no | no | no |
| Operations-leader page | yes | yes | yes | no | yes | no | no | no |
| Audit packet (also `records.export` on all sites) | yes | no | no | no | yes (if granted) | no | no | no |
| See cost columns and cost KPIs (also `view_costs` at the site) | yes | no | yes | no | yes | no | no | no |
The operations-leader page and the executive summary view need the catalogue-access rule (BR-RPT-05) plus `reports.view`; the Planner may open the page but sees cost tiles as "Not available for your role". Permission tests: matrix per role per route 200, 403 or 404; menu entries absent where the verb is missing.

## 17. Settings that change what reports show, and rule data (RPT-13; D8; RS2, RS12)
| Setting (where it lives) | Default | Edited on | Who | Approval |
|---|---|---|---|---|
| Overdue rule (KPI `wo.overdue_count` params `grace_days`, `overdue_basis`) | grace 0, due date, site time zone | scr-kpi-settings | draft `reports.administer` | different `reports.approve`, effective from a future date, audited old and new |
| Schedule-compliance basis (`wo.schedule_compliance` param `basis`) | count | scr-kpi-settings | same | same |
| Downtime cost rate (`cost.downtime` params `rate_source`, `flat_usd_per_hour`; the effective-dated rates themselves stay in `app.downtime_cost_rate`, AST-29) | asset_rate | scr-kpi-settings | same | same |
| Slow-mover days (`inv.slow_movers` param `no_issue_days`) | 180 | scr-kpi-settings | same | same |
| Placeholder list, include-imported, top-N, windows (other version parameters) | section 12 | scr-kpi-version | `reports.edit` draft | different `reports.approve` |
| KPI targets | none | scr-kpi-targets | `reports.edit` | none (audited) |
| Alert thresholds and cooldown | none | scr-kpi-alerts | `reports.edit` | none (audited) |
| Budgets | none | scr-rpt-budgets | `reports.edit` | none (audited) |
**Rule data (new rule sets read through `RuleLookup`; "orchestrator default, to confirm"; platform-seeded, overridable by an organization only through the Rules draft and approve path):** `reporting.rag` (`amber_band_pct` 10), `reporting.query` (`max_rows` 5000, `timeout_seconds` 30), `reporting.export` (`max_rows` 50000, `queue_over_rows` 10000, `batch_rows` 1000), `reporting.print` (`max_rows` 2000), `reporting.trend` (`periods` 12), `reporting.snapshot` (`repair_days` 7), `reporting.alert` (`cooldown_min_hours` 1, `cooldown_max_hours` 720, `cooldown_default_hours` 24, `max_recipients` 25, `refire_policy` after_recovery_or_cooldown), `reporting.schedule` (`max_recipients` 50, `max_per_cycle` 20, `claim_timeout_minutes` 15), `reporting.dashboard` (`max_tiles` 12), `reporting.packet` (`max_total_mb` 200, `max_attachment_mb` 50), `reporting.share` (`max_shares_per_object` 20). KPI parameter defaults live in the KPI versions (section 12), not in rule data.
The effective-from rule, the different-approver rule and the no-back-dating rule apply to every row marked "different `reports.approve`". Where the existing PM definition governs (grace days, counting values for PM compliance), the Scheduling approval path stays the only path.

## 18. Audit events (EXACT; one constants class `ReportingEvents` in `Wrenchwell.Modules.Reporting.Contracts`; entity-type constants; registry check test)
Three segments `module.entity.transition`, lower snake, unique; a structural test lists each name once, checks three segments and that every transition of every state table in this spec writes its event (CSE-27: no state change without an event; REUSE pattern `Structural/Run5RoundR3Tests.cs:226`). Written through `IAuditWriter.WriteAsync` in the caller's unit of work (the Worker jobs use `SystemJob(sp, kind)`, actor kind system). Payloads never hold rows, addresses, tokens, secret values, or a cost figure the actor may not see. The audit entity-type filter list gains `kpi_definition`, `kpi_target`, `kpi_alert_rule`, `report_budget`, `saved_report`, `dashboard`, `report_schedule`, `export` (REUSE `features/audit/audit.ts` pattern).
| Event | When | Payload | Actor kind |
|---|---|---|---|
| `reporting.kpi.version_drafted` | KV1, KV2 | kpi code, version no, changed parameter names with old and new values, effective_from, reason, kind (`created`, `edited`) | human |
| `reporting.kpi.version_approved` | KV3 | kpi code, version no, approver, drafter, effective_from | human |
| `reporting.kpi.version_superseded` | KV4, KV5 | kpi code, version no, superseded_by, kind (`replaced`, `discarded`), reason | human, system |
| `reporting.kpi.target_set` | target create or change (and each imported target row) | kpi code, site, asset class, old and new value, effective_from | human, import |
| `reporting.alert.rule_saved` | AR1 to AR4 | rule name, kpi, site, comparison, threshold, cooldown, recipient count (not ids), kind (`created`, `edited`, `paused`, `resumed`) | human |
| `reporting.alert.rule_retired` | AR5 | rule name, reason | human |
| `reporting.alert.fired` | AR6 | rule, kpi, version, period, value, threshold applied, recipient count, suppressed flag | system |
| `reporting.budget.set` | BG1, BG2 | site, month, category, old and new amount, kind (`set`, `retired`, `imported`) | human, import |
| `reporting.snapshot.superseded` | SN2 | kpi, scope, period, old and new value, reason | human, system |
| `reporting.report.saved` | SR1, SR2, SR5 | name, dataset, column count, filter count, kind (`created`, `edited`, `copied`), copied_from | human |
| `reporting.report.shared` | SR3 | report id, kind (`shared`, `unshared`), share targets (role names, site codes) | human |
| `reporting.report.retired` | SR4 | name, reason, schedules paused | human |
| `reporting.dashboard.saved` | dashboard create, edit, copy | name, kind, tile count, layout summary, kind (`created`, `edited`, `copied`, `role_default_edited`) | human |
| `reporting.dashboard.shared` | dashboard share, unshare | dashboard id, kind, targets | human |
| `reporting.dashboard.retired` | dashboard retire | name, reason, schedules paused | human |
| `reporting.schedule.created` | SC1, SC2 | name, source, frequency, time, format, recipient count, kind (`created`, `edited`) | human |
| `reporting.schedule.paused` | SC3 | name, reason | human, system |
| `reporting.schedule.resumed` | SC4 | name | human |
| `reporting.schedule.retired` | SC5 | name, reason | human |
| `reporting.delivery.recorded` | DL2, DL3, "Send now" | schedule, run, recipient id, method, status (`recorded`, `skipped`), skip reason, row count, cost_included | system, human |
| `reporting.export.created` | every CSV export, print, queued export, library or delivery-log export | report or dataset code, filter summary, row count, sites scope, cost flag, format | human |
| `reporting.packet.created` | audit packet job completes | record type and id, file count, size, cost flag | human |
| `reporting.webhook.subscribed` | PLT-30 (platform entry; the constant is declared here) | subscription id, event types (never the URL secret) | human |
| `reporting.webhook.revoked` | PLT-30 | subscription id, reason | human |
| `reporting.sandbox.created` | PLT-32 (operator realm entry; constant declared here) | organization id, template | operator |
| `reporting.sandbox.reset` | PLT-32 | organization id | operator |
**Added by this spec beyond the D21 list (6):** `reporting.alert.rule_saved`, `reporting.alert.rule_retired`, `reporting.alert.fired`, `reporting.budget.set`, `reporting.snapshot.superseded`, `reporting.dashboard.shared`. Reason: D21 lacks names for alert, budget, recompute and dashboard-share transitions, and CSE-27 forbids a state change without an event. Flagged as SA-7. Total: 20 names from D21 plus 6 = 26, the 26 rows of the table.
Also consumed, written by other modules: `inventory.export.created`, `purchasing.export.created`, `scheduling.export.created` stay as they are for their own exports; migrated exports (15.4) keep their module event (the reporting event is for reporting exports), so no module loses its audit name.

## 19. Retention, isolation and migrations (D21, D22; RS9)
**Retention (D21; each record type registered with an explicit purge flag in `system-seed.json` `record_types` through `SystemSeeder.RegisterRecordTypesAsync`; REUSE `Data/Setup/SystemSeeder.RecordTypes.cs:21-`, `RetentionService`, `rules.legal_hold`; triggers from the set `created closed cancelled retired left_control deactivated superseded`):**
| Record type (table) | Trigger event | Purge | Notes |
|---|---|---|---|
| `kpi_definition` | retired | RETAINED, no purge | |
| `kpi_definition_version` | superseded | RETAINED | the history of every number |
| `kpi_target` | superseded | RETAINED | |
| `kpi_alert_rule`, `kpi_alert_recipient` | retired | RETAINED | |
| `kpi_alert_firing` | created | RETAINED (this spec; conservative) | |
| `kpi_snapshot` | superseded | RETAINED | indefinitely (RPT-06 history; PLT-23 engine may later set a period) |
| `report_budget` | retired | RETAINED | |
| `saved_report`, `report_share`, `dashboard`, `dashboard_tile` | retired | RETAINED (retire only) | |
| `report_schedule`, `report_schedule_recipient` | retired | RETAINED | |
| `report_schedule_run` | created | PURGEABLE after 400 days (operational claim) | with the deliveries |
| `report_delivery` | created | PURGEABLE after 400 days (operational log, D21; rule data `reporting.retention` `delivery_days` 400) | purge only through the retention job and `tg_guard_retention_delete`; legal hold respected |
| delivered CSV files (`file_object`, attached_to_type `report_delivery`) | created | PURGEABLE after 400 days with the delivery | retention stamped by `IRetentionStamper.StampAsync` |
| queued export files and audit packet files | created | PURGEABLE after 30 days (rule data `reporting.retention` `export_file_days` 30, orchestrator default, to confirm; RS: files hold exported data, the audit event stays) | |
| `webhook_event` | created | PURGEABLE after 90 days | platform entry |
No DELETE grant on any new table; no user delete route (`DeleteGuard`, `Api/Infrastructure/DeleteGuard.cs:11-37` allow-list is NOT extended). The nightly retention job reads `rules.v_purge_candidates` (REUSE M011). RS9.
**Tenant isolation (D22), every new table:** composite PK `(org_id, id)` UUIDv7 CHECK; composite FKs including `org_id`; `ENABLE` and `FORCE ROW LEVEL SECURITY` with policy `ww_tenant_isolation` on `app.org_id`; `REVOKE ALL FROM PUBLIC`; grants without DELETE (`kpi_alert_firing`: SELECT and INSERT only; `kpi_definition_version`, `kpi_snapshot`, `report_delivery`: no TRUNCATE and guarded UPDATE only); `tg_bump_row_version` where mutable; `tg_reject_delete`; `tg_reject_truncate`; `tg_immutable_keys` on keys and created columns; a `SchemaCatalogExtras.cs` entry (`Data/HandWritten/SchemaCatalogExtras.cs`, so the tenant full export includes it); the data dictionary regenerated (`node tools/schema-doc/gen.mjs`); the `migrations.lock.json` hash (`MigrationLockTests`); a `[Migration]` class.
**Tests (names proposed; the class NAME contains "Isolation" and each table has NC1_ read and NC2_ write methods with an owner-context negative control, `scripts/ci/check-negative-controls.sh`):** `KpiIsolationTests` (kpi_definition, version, target, alert rule, recipient, firing), `SnapshotIsolationTests`, `ReportBudgetIsolationTests`, `SavedReportIsolationTests` (saved_report, report_share), `DashboardIsolationTests` (dashboard, tile), `ScheduleIsolationTests` (schedule, recipient, run, delivery); a structural coverage test `Run6ReportingIsolationCoverageTests` that every one of the 16 tables is named in an Isolation class with NC1_ and NC2_ (REUSE pattern `Structural/Run5RoundR4Tests.cs:203-210`); cross-org and cross-site tests for reports, exports and API reads, each with a failing negative control (`stack-rules.md:46`); `OperatorBoundaryTests` extended to name the Reporting module (no operator service, endpoint or auth file may name the Reporting module's tenant context); `ModuleReferenceTests` (Reporting references only Contracts); `NoEgressAndNoLicenceTests` (no `HttpClient` added; `egress.md` unchanged by this spec); `EndpointMetadataTests` (every route marked).
**Migrations (the Developer decides final numbers; M001 to M068 frozen; addendum section 4):** M069 reporting core (KPI definition, version, target, alert tables, snapshot, budget; `org_kind`, import `target_kind` CHECK widened for `kpi_targets`, record types), M070 saved reports, shares, dashboards, tiles, schedules, recipients, run claims, deliveries, M071 read views `reporting.v_*` and the `ww_reporting` NOLOGIN role (D27, platform entry), M072 webhooks (platform), M073 carry-over constraints (not Reporting).

## 20. Screens and registry (ids are final; mockup file `design/ui-spec/<id>.html`)
Menu group "Reports" (new `MenuGroup.id` `reports`; the closed union at `shell/menu.ts:26` is widened deliberately and the menu specs amended with a register entry, D23; whole-menu count change recorded as in Run 5 K246) with items Dashboards, Report catalog, Report builder, Saved reports, KPI library, Targets, Schedules, Data quality, Compliance, Audit packets, API and webhooks, Imports and exports. ONE lazy parent route `reports` (`reports.routes.ts`, `needs('reports.view')` at the parent; child guards for the catalogue-access rule), literal segments declared before `:id` routes, `withLeaveGuard` on forms, a `menu-run6-*.spec.ts`. Tokens `--ww-*` (UI Standard), stable `data-ww-form` names, row counts, one main action disabled with reason, `ui_reviewed: auto`. Charts: hand-written SVG components (sparkline, bar, line with target) in a lazy chunk under the `reports` parent; no library; the initial bundle never raised. Phone layout at 320 px for dashboards and the report viewer. Route proposals are not binding.
### 20.1 Registry
Roles: ADM Administrator, PLN Planner, SUP Supervisor, TEC Technician, AUD Auditor, STR Storeroom (V = view). "Cat" = the catalogue-access rule (BR-RPT-05).
| Screen id | Kind | Aggregate | Route (proposed) | Purpose | Data shown | Actions (controls) | Permissions | Items | Tag |
|---|---|---|---|---|---|---|---|---|---|
| `scr-rpt-home` | dashboard (Home) | agg-dashboard | `/` and `/reports/home` | the person's role dashboard | tiles from snapshots and live lists, "As of" per tile, tile states | Make my copy, Edit dashboard (to scr-rpt-dash-edit), Home (links) | `reports.view` (all roles holding it) | RPT-19, D28 | NET-NEW; EXTENDS `HomePage` (`features/admin/users.ts:582-585`) |
| `scr-rpt-dash-edit` | edit | agg-dashboard | `/reports/dashboards/:id/edit` | edit a role default or a personal or custom dashboard; share | tile list, picker (KPIs, saved reports, lists), layout preview | Add tile, Move up, Move down, Remove tile, Save dashboard, Share, Cancel | owner; `reports.administer` for role defaults; share by owner | RPT-19, RPT-22 | NET-NEW |
| `scr-rpt-dash-list` | list-search | agg-dashboard | `/reports/dashboards` | my, shared and role dashboards | name, kind, owner, shared with, state, updated | Tabs Mine, Shared with me and Role defaults, New dashboard, Open, Copy, Retire (with Pause and retire), Show retired | `reports.view` + Cat (create `reports.create`) | RPT-22 | NET-NEW |
| `scr-rpt-ops-leader` | dashboard | agg-dashboard | `/reports/operations` | fixed operations-leader page by site with trend | 12 fixed tiles, site filter, trend, definition links, top bad actors | Site filter, Open definition, Open trend, Print view | `reports.view` + Cat; cost tiles need view_costs | RPT-20, RPT-19 | NET-NEW |
| `scr-rpt-catalog` | list-search | catalogue | `/reports/catalog` | the 30 standard reports by family | title, description, family, dataset, KPI link | Search, Filter by family, Open report, Definition | `reports.view` + Cat and dataset verb | RPT-01 | NET-NEW |
| `scr-rpt-viewer` | read | catalogue, saved report | `/reports/view/:code`, `/reports/saved/:id` | run a report, filter, sort, drill, export | rows, filters, as-of or Live, definition panel, cost-hidden notice | Filter, Sort, Group drill, Export CSV, Export status panel, Cancel export, Download, Print view, Save as report, Schedule this, Definition | `reports.view` + Cat + dataset verb; export `reports.export` | RPT-01, RPT-07, RPT-23 | NET-NEW |
| `scr-rpt-builder` | add and edit | agg-saved-report | `/reports/builder`, `/reports/builder/:id` | compose a report over allow-listed datasets | dataset picker, columns, filters, sort, group, aggregates, chart, live preview with row count | Choose dataset, Add column, Add filter, Add sort, Group by, Hidden-columns note, Preview, Save report, Share (dialog lists current shares), Cancel | `reports.create` + dataset verb | RPT-02 | NET-NEW |
| `scr-rpt-saved` | list-search | agg-saved-report | `/reports/saved` | my and shared reports | name, dataset, owner, visibility, shared with, state | Tabs Mine and Shared with me, Open, Share, Unshare, Copy as new, Retire (with Pause and retire), Schedule, Show retired | `reports.view` + Cat; edit own `reports.create` | RPT-02, RPT-22 | NET-NEW |
| `scr-kpi-library` | list-search | agg-kpi-definition | `/reports/kpi` | the 50 KPI definitions with the card | name, family, unit, version in force, effective_from, target, source note | Search, Filter by family, Filter "Pending approval" (count chip), Open card, Open trend, Open versions, Export CSV | `reports.view` + Cat; export `reports.export` | RPT-08 | NET-NEW |
| `scr-kpi-version` | edit-detail (declared, process-specific) | agg-kpi-definition | `/reports/kpi/:code/versions` | draft, compare, approve a version | version list, parameter form, built formula preview, diff, status, drafter, approver | New draft, Save draft, Discard draft, Approve, Compare versions | draft `reports.edit`; approve `reports.approve` (different person) | RPT-08, RPT-13 | NET-NEW |
| `scr-kpi-settings` | form | agg-kpi-definition | `/reports/kpi/settings` | overdue rule, compliance basis, downtime rate, slow-mover days | current values with version and effective date, draft form, pending draft | Save as draft, Open pending draft | `reports.administer` (draft), `reports.view` read | RPT-13 | NET-NEW |
| `scr-kpi-targets` | list-search with edit | agg-kpi-target | `/reports/kpi/targets` | targets per KPI, site, class | KPI, site, class, value, direction, effective dates, "No target set" | Set target, Filter, Show history | `reports.view` + Cat; edit `reports.edit` | RPT-14 | NET-NEW |
| `scr-kpi-trend` | read | agg-kpi-snapshot | `/reports/kpi/:code/trend` | one KPI over 12 periods with target, RAG, version ticks | line with target, table of periods, value, RAG text, version, as-of | Site filter, Period kind, Show alert threshold, Open definition, Recompute this period, Compute now | `reports.view` + Cat + source verb; recompute `reports.administer` | RPT-14, RPT-07 | NET-NEW |
| `scr-kpi-alerts` | list-search with edit | agg-kpi-target | `/reports/kpi/alerts` | threshold alert rules and firings | rules, state, last fired; History tab | New alert rule (shows current value and as-of), Edit, Pause, Resume, Retire, History (with suppressed flag) | `reports.view` + Cat; edit `reports.edit` | RPT-04 | NET-NEW |
| `scr-rpt-budgets` | list-search with edit | agg-report-budget | `/reports/budgets` | budgets per site, month, category | site, month, category, amount, state, "No budget set" | Set budget, Retire budget, Filter | `reports.edit`; view with `view_costs` | RPT-27 | NET-NEW |
| `scr-rpt-schedules` | list-search | agg-report-schedule | `/reports/schedules` | schedules and their next and last run | name, source, frequency, time, format, recipients count, state, last run rows | New schedule, Edit, Pause, Resume, Retire, Open log, Dropped-recipients chip, Show retired | `reports.view` own; `reports.administer` all | RPT-03 | NET-NEW |
| `scr-rpt-schedule-form` | add and edit | agg-report-schedule | `/reports/schedules/new`, `/:id/edit` | define a schedule | source picker, frequency, day, time, format, recipient picker with access check | Source picker, Kind (report delivery or executive summary), Save schedule, Preview, Send now to me, Cancel | `reports.create` (+ `reports.export` for others) | RPT-03, RPT-21 | NET-NEW |
| `scr-rpt-deliveries` | list-search (declared) | agg-report-schedule | `/reports/deliveries` | the delivery log | when, schedule, recipient, method, status, row count, skip reason | Tabs Log and Delivered to me, Filter, Run column, Open, Download, Open schedule, Export CSV | owner own; `reports.administer`; AUD read; tab Delivered to me: `reports.view` (own rows) | RPT-03 | NET-NEW |
| `scr-rpt-dq` | dashboard | catalogue | `/reports/data-quality` | counts by kind, site, age with trend | tiles by kind, trend, links to fixers | Filter, Open fixing screen, Open report | `reports.view` + Cat + `data_quality.view` | RPT-18 | NET-NEW, REUSE view and list |
| `scr-rpt-compliance` | hub | catalogue | `/reports/compliance` | compliance reports and "not set up" notices | counts and links to RW-CM-01 to 07 | Open report, Definition | `reports.view` + Cat + source verbs | RPT-15 | NET-NEW |
| `scr-rpt-packet` | request and status (declared) | catalogue | `/reports/packets` | request and fetch an audit packet | record picker, options, job status, finished packet | Request packet, Without attachments, Download, Cancel request | `reports.export` + `records.export` all sites | RPT-17 | NET-NEW; EXTENDS `AuditPacketAsync` |
| `scr-rpt-exec-summary` | print view | agg-dashboard | `/reports/executive-summary` | monthly summary print view | the ops-leader snapshot figures, as-of | Print, Open schedule | `reports.view` + `reports.export` | RPT-21 | NET-NEW |
Declare-and-register notes (Modeling Standard 6.3): `scr-kpi-version`, `scr-rpt-deliveries` and `scr-rpt-packet` are process-specific screens declared by this module and registered back into it; there is exactly one edit surface per aggregate (dashboard: scr-rpt-dash-edit; saved report: scr-rpt-builder; schedule: scr-rpt-schedule-form; KPI version: scr-kpi-version; target and alert rule and budget: inline edit on their list screens as one master-detail).
### 20.2 Stable form names (added to the form-key guard)
`rpt-dash-edit-form`, `rpt-dash-share-form`, `rpt-builder-form`, `rpt-share-form`, `kpi-version-form`, `kpi-settings-form`, `kpi-target-form`, `kpi-alert-form`, `rpt-budget-form`, `rpt-schedule-form`, `rpt-packet-form`, `rpt-recompute-form`. (Form-key spec has a hard count: MEASURED_FORMS, Run 5 K246; the Developer adds these 12 and re-bases.)
### 20.3 Registered platform screens, not specified here
`scr-api-docs` (PLT-29), `scr-wh-subscriptions` (PLT-30), `scr-sbx-operator` (PLT-32, operator realm), `scr-wiz-onboarding` (PLT-54), `scr-imp-catalog` (PLT-31). The platform entries own their acceptance; this spec only requires that `scr-imp-catalog` lists the `kpi_targets` template and the report exports.
### 20.4 Existing screens with edits (no rename of an accessible name)
`HomePage` (renders the role dashboard when `reports.view` is held; keeps "Home (links)"), `scr-pm-compliance` (shows the computed PM compliance percentage under the KPI version in force and a link to RW-PM-01), the assets data-quality list (link "Open data-quality dashboard"), `shell/menu.ts` (group `reports`), the organization settings screen (a pointer "KPI settings" to `scr-kpi-settings`; the setting lives on the KPI screen, not duplicated).
### 20.5 Acceptance for each screen (kept for the entries and mockups)
- **scr-rpt-home:** Given a Technician with `reports.view`, then Home shows own-data tiles only and no cost tile; Given a person without `reports.view`, then the card Home shows as before.
- **scr-rpt-dash-edit:** Given a personal copy, when a 13th tile is added, then 422 `dashboard_tile_limit` and the Add control says "12 of 12 tiles".
- **scr-rpt-ops-leader:** Given a site with no budget, then the cost tile reads "Not set up" (not 0); every tile has "Definition" one tap away.
- **scr-rpt-catalog:** Given a Planner, then purchasing and cost reports are absent from the list; Given an Auditor, then all 30 reports appear (cost ones with cost columns).
- **scr-rpt-viewer:** Given a caller without `view_costs`, then cost columns are absent and the notice "Cost columns hidden for your role" shows; the as-of label or "Live" is always present.
- **scr-rpt-builder:** Given an unlisted column in a pasted spec, then 422 `spec_unknown_column`; Given 5001 matching rows, then the preview shows 5000 with "Narrow the filter".
- **scr-rpt-saved:** Given a shared report whose owner retired it, then viewers see "This report was retired" and Copy as new.
- **scr-kpi-library:** Given a KPI with no target, then "No target set" shows and no RAG colour.
- **scr-kpi-version:** Given the drafter opens their own draft, then Approve is disabled with "You drafted this version"; Given effective_from today minus 1, then Save refused.
- **scr-kpi-settings:** Given a drafted overdue rule of 2 grace days effective 2026-12-01, then the card shows both the version in force and the pending draft.
- **scr-kpi-targets:** Given a back-dated effective date, then 422 `target_effective_date_past`.
- **scr-kpi-trend:** Given a version change in the window, then a tick "Definition changed v1 to v2" shows and the earlier points keep v1.
- **scr-kpi-alerts:** Given a rule that fired for a period, when the job runs twice, then one firing exists.
- **scr-rpt-budgets:** Given a retired budget, then the tile shows "Not set up".
- **scr-rpt-schedules / scr-rpt-schedule-form:** Given a recipient without the dataset verb, then Save lists them as invalid; Given a monthly schedule on day 31, then 422 (use Last day).
- **scr-rpt-deliveries:** Given a recipient who lost access, then a Skipped row with reason `access_lost` shows and no content was built.
- **scr-rpt-dq:** Given a viewer with `data_quality.view` at one site, then counts are for that site only.
- **scr-rpt-compliance:** Given no Safety pack, then the permit log card reads "Not set up".
- **scr-rpt-packet:** Given a work order with 20 events and 5 attachments, then the packet is ready within one minute and the manifest lists 5 hashes.
- **scr-rpt-exec-summary:** Given a Supervisor, then cost tiles show and the figures equal the dashboard's snapshot figures for the same as-of.

## 21. Business rules grid (BR-RPT-nn; RS tags = rulings for Scott)
| BR | Rule | Source | RS |
|---|---|---|---|
| BR-RPT-01 | Report access is necessary, not sufficient: every row, tile, export, delivery and API read needs the dataset's source verb at the row's site | D2, D3, RPT-05 | RS1 |
| BR-RPT-02 | A record or row outside the caller's sites is absent from results and answers 404 by id; a missing verb answers 403 and the menu entry is hidden | D3, RPT-05 | RS1 |
| BR-RPT-03 | Reporting lives inside the tenant scope; a hosted operator never reads tenant report data | D3, PLT-43 | RS1 |
| BR-RPT-04 | Cost columns are omitted (absent, never zero) without `work_orders.view_costs` at the site; purchasing prices need `purchasing.order` or `approve`; API keys never see costs | D3, D16 | RS1 |
| BR-RPT-05 | Catalogue access = `reports.view` plus at least one of create, export, approve, administer; `view` alone gives the role dashboard and the "Delivered to me" tab only | D2 (reading) | RS1 |
| BR-RPT-06 | No tier, pack or plan flag hides a report, dashboard or export | RPT-06 | - |
| BR-RPT-07 | Only allow-listed datasets and columns are reachable; no SQL text from a client | D10 | RS1 |
| BR-RPT-08 | The KPI library is the seeded catalogue; adding a KPI code is a product change (compute code), not a screen action | D4 | - |
| BR-RPT-09 | The displayed formula, inclusion rule and time basis are built from the saved parameters by the same code that computes | D4, stack-rules 38 | - |
| BR-RPT-10 | Every KPI result carries its definition version | D4 | - |
| BR-RPT-11 | A new version never rewrites a stored snapshot; a recompute supersedes with a reason | D4, D5 | RS12 |
| BR-RPT-12 | A period's value uses the version in force on its end date | D4 | - |
| BR-RPT-13 | KPI compute and RAG functions are deterministic and `[RuleGoverned]`; no literal threshold in code | D4 | - |
| BR-RPT-14 | `effective_from` is today or later when a version is drafted and again when it is approved | D4, D8 | RS2 |
| BR-RPT-15 | Changes to overdue rule, compliance basis, downtime rate and any KPI parameter are drafted by one person and approved by a different holder of `reports.approve` | D8 | RS2 |
| BR-RPT-16 | Approver differs from drafter (service check and CHECK constraint); no small-site exception | D4 | RS2 |
| BR-RPT-17 | At most one open Draft per KPI | D4 | - |
| BR-RPT-18 | Targets are never back-dated; an edit is a new row; audited with old and new value; no second approver | D8, D9 | - |
| BR-RPT-19 | No benchmark claim anywhere; targets are customer-set | DG2 | - |
| BR-RPT-20 | Every KPI card shows formula, inclusion rule, time basis, version, setting in force and the as-of or Live label | RPT-08, DG2 | - |
| BR-RPT-21 | Records a KPI excludes are counted and shown, never silently dropped | D7 | - |
| BR-RPT-22 | Imported records and `kpi_excluded` orders are excluded by default and counted; including them is a version parameter | RPT-08 | RS2 |
| BR-RPT-23 | A retired saved report, dashboard, schedule, alert rule or budget is read-only; "Copy as new" is the way back; nothing is deleted | D11, D22 | RS9 |
| BR-RPT-24 | Sharing never widens data: each viewer's tiles and rows are evaluated with the viewer's own access | D11, RPT-22 | RS1 |
| BR-RPT-25 | A shared tile or report the viewer cannot read is replaced by a notice | D11 | RS1 |
| BR-RPT-26 | One Active default dashboard per baseline role; only `reports.administer` edits it; a personal copy is independent of later changes | D11 | - |
| BR-RPT-27 | Role dashboards and the operations-leader page never show a tile whose data the viewer may not see | D3 | RS1 |
| BR-RPT-28 | Home renders the role dashboard when the person holds `reports.view`; the card page stays as "Home (links)"; existing accessible names are kept | D28 | - |
| BR-RPT-29 | A dashboard holds at most 12 live tiles (rule data) | RPT-19 | - |
| BR-RPT-30 | Snapshot and KPI components are additive (numerator and denominator); rollups across visible sites sum components | D5 | - |
| BR-RPT-31 | Operational lists are live and never cached; trend and heavy analytics read snapshots labelled "As of"; no cache layer is added | D5, RPT-07 | - |
| BR-RPT-32 | Only the nightly job writes snapshots, only for closed periods, idempotently; replacement supersedes with a reason | D5, D26 | - |
| BR-RPT-33 | Missing or restricted cost is "Not available for your role" or "not available", never 0; pre-cutover parts cost is counted as not available | D3, D7 | RS1 |
| BR-RPT-34 | A cost KPI alert, tile or delivery reaches only people with the cost verb at the site | D3, D9 | RS1 |
| BR-RPT-35 | Stock value is on_hand times average cost, never a sum over ledger costs | D6, grounding_A 3.4 | - |
| BR-RPT-36 | Overdue and period boundaries are evaluated in the site time zone; a multi-site day is labelled "site-local days" | D7 | - |
| BR-RPT-37 | Schedule recipients are users only; recipients other than the owner require `reports.export` on the creator | D12 | RS3 |
| BR-RPT-38 | Each delivery evaluates THAT recipient's access; a recipient who lost access or is inactive is skipped, marked and logged | D12 | RS3 |
| BR-RPT-39 | A delivery is a link, never an attachment; email is enqueued through `INotifier` only; nothing leaves the organization's own mail server | D12, D25 | RS3 |
| BR-RPT-40 | One run per schedule per period (claim row); no catch-up of missed runs; a retried run delivers nothing twice | D26 | - |
| BR-RPT-41 | The delivery log records who, when, method, status and row count, never the rows | D12 | RS3 |
| BR-RPT-42 | Retiring a report or dashboard pauses its schedules (with audit) or is refused | D11, D12 | - |
| BR-RPT-43 | Alert recipients are users only and are re-evaluated at fire time; one firing per rule and period; hysteresis or cooldown | D9 | RS3 |
| BR-RPT-44 | An alert notification never carries rows or cost values the recipient may not see | D9 | RS1 |
| BR-RPT-45 | An unknown column or operator is 422; a cost column without the verb is 422 `spec_cost_column_denied` | D10 | RS1 |
| BR-RPT-46 | Builder row cap and statement timeout come from rule data | D10 | - |
| BR-RPT-47 | Export needs `reports.export` plus the source area's verb at the site and the cost gates (the stricter applies) | D13 | RS5 |
| BR-RPT-48 | The row cap (default 50 000, to confirm) is checked before the first byte; above it 422 `export_too_large` and no event | D13 | RS5 |
| BR-RPT-49 | CSV is streamed in batches; no whole-set list and no whole-file buffer | D13 | - |
| BR-RPT-50 | Exports above the queue threshold run as a background job delivered to the requester only | D13 | RS5 |
| BR-RPT-51 | CSV neutralisation covers leading line feed, whitespace before a trigger and full-width triggers; Restore is exact | CSE-R5-48 | RS5 |
| BR-RPT-52 | Exactly one audit event per export, never rows; calibration lists put never-calibrated instruments first | D13, D24 | RS5 |
| BR-RPT-53 | PDF is not produced; print view and CSV only, and no screen says "sent" for an enqueued or recorded delivery | D12, D13 | RS4 |
| BR-RPT-54 | The audit packet needs `records.export` on all sites, the record visible to the requester, is built by a queued job, and carries a hashed manifest | D14 | RS5 |
| BR-RPT-55 | A packet includes cost only with `view_costs` and internal comments only with `comments.view_internal` | D14, D3 | RS1 |
| BR-RPT-56 | Permit log and legal-hold-style sources not set up show "Not set up"; no compliance claim is made | D14 | - |
| BR-RPT-57 | The data-quality dashboard adds no new kinds; placeholder text does not count as complete | D15, RPT-18 | - |
| BR-RPT-58 | Budgets are typed by a person, never imported from a GL; a site with no budget is "not set up" | D7 | - |
| BR-RPT-59 | Every new table: composite PK, FORCE RLS, no DELETE, isolation class with NC1_ and NC2_ | D22 | RS1 |
| BR-RPT-60 | Every state transition writes one three-segment audit event in the same unit of work | D21 | RS9 |
| BR-RPT-61 | Record types carry explicit purge flags: versions, targets, snapshots, saved reports, dashboards, schedules retained; deliveries 400 days; webhook events 90 days | D21 | RS9 |
| BR-RPT-62 | State-changing endpoints take `X-Client-Operation-Id`; creates accept a client UUIDv7 | D26 | - |
| BR-RPT-63 | One lazy parent route; no chart library; the initial bundle is never raised | D23 | - |
| BR-RPT-64 | The KPI defaults, thresholds and budgets are orchestrator defaults to confirm with a practitioner | D7 | RS12 |
| BR-RPT-65 | An API key reads reports only with scope `reports.view` or `reports.export` and the same gates; cost columns are absent | D16 | RS1 |
| BR-RPT-66 | Deleting is not offered: retire, supersede, pause | D11, D22 | RS9 |
| BR-RPT-67 | A recipient, alert recipient or sharer may name only existing users, roles and sites; an inactive user is refused | D12, D9 | RS3 |

## 22. Error and refusal catalogue (codes are stable strings in the problem body `code`; REUSE `Problems.WriteAsync`, `CodedException`)
| # | HTTP | Code | When | Tag |
|---|---|---|---|---|
| 1 | 404 | `not_found` | another organization's object, a record outside the caller's sites, or a missing id (same body for all) | REUSE |
| 2 | 404 | `dataset_not_found` | dataset unknown or hidden for the caller | NET-NEW |
| 3 | 404 | `report_not_found` | catalogue code unknown or hidden for the caller | NET-NEW |
| 4 | 403 | `forbidden_verb` | missing area verb | REUSE |
| 5 | 403 | `needs_all_sites` | audit packet or role default edit without the all-sites grant | REUSE |
| 6 | 412 | `conflict` | stale `row_version`; server values returned | REUSE |
| 7 | 422 | `kpi_parameter_invalid` | a parameter outside its schema (field errors listed) | NET-NEW |
| 8 | 422 | `kpi_no_change` | draft equals the version in force | NET-NEW |
| 9 | 409 | `kpi_draft_exists` | a Draft already exists for the KPI | NET-NEW |
| 10 | 409 | `kpi_effective_date_passed` | approval after the effective date arrived | NET-NEW |
| 11 | 409 | `kpi_self_approval` | the approver is the drafter | NET-NEW |
| 12 | 409 | `not_in_state` | a transition from the wrong state (two clicks, stale page) | REUSE pattern |
| 13 | 422 | `reason_required` | a reason is required and missing | REUSE |
| 14 | 422 | `target_value_invalid` | not numeric, negative, direction `none` | NET-NEW |
| 15 | 422 | `target_effective_date_past` | back-dated target | NET-NEW |
| 16 | 422 | `target_grain_unsupported` | asset class on a KPI without class grain | NET-NEW |
| 17 | 422 | `alert_threshold_required` | fixed threshold missing | NET-NEW |
| 18 | 422 | `alert_recipient_invalid` | not a user, inactive, or no source access | NET-NEW |
| 19 | 422 | `alert_cooldown_out_of_range` | outside rule-data bounds | NET-NEW |
| 20 | 422 | `alert_recipients_too_many` | above the cap | NET-NEW |
| 21 | 409 | `alert_rule_name_taken` | duplicate live name | NET-NEW |
| 22 | 422 | `budget_total_conflict` | a `total` row and a split row for one site-month | NET-NEW |
| 23 | 409 | `budget_exists` | an Active budget row for the scope exists | NET-NEW |
| 24 | 422 | `spec_unknown_column` | a column outside the dataset | NET-NEW |
| 25 | 422 | `spec_operator_invalid` | an operator not allowed for the column type | NET-NEW |
| 26 | 422 | `spec_cost_column_denied` | a cost or price column without the verb | NET-NEW |
| 27 | 422 | `spec_too_many_columns` | over 30 columns, 10 filters, 3 sorts or 5 aggregates | NET-NEW |
| 28 | 422 | `spec_group_invalid` | a group-by or aggregate not allowed | NET-NEW |
| 29 | 409 | `report_name_taken` | duplicate Active name for the owner | NET-NEW |
| 30 | 409 | `dashboard_name_taken` | duplicate Active name | NET-NEW |
| 31 | 409 | `report_has_active_schedules` | retire without "Pause and retire" | NET-NEW |
| 32 | 409 | `dashboard_protected` | retire of a role default or the operations-leader page | NET-NEW |
| 33 | 422 | `copy_not_shareable` | sharing a personal copy | NET-NEW |
| 34 | 422 | `dashboard_tile_limit` | more than 12 live tiles | NET-NEW |
| 35 | 422 | `share_target_invalid` | unknown role or site, or sharing exceeds the cap | NET-NEW |
| 36 | 422 | `schedule_source_invalid` | no source or both | NET-NEW |
| 37 | 422 | `schedule_recipient_invalid` | inactive, not a user, or lacking `reports.view` or the source verb | NET-NEW |
| 38 | 422 | `schedule_format_invalid` | `csv` on a dashboard | NET-NEW |
| 39 | 422 | `schedule_time_invalid` | day 29 to 31 without `last_day`, bad time | NET-NEW |
| 40 | 409 | `schedule_name_taken` / `schedule_source_retired` | duplicate name / retired source | NET-NEW |
| 41 | 422 | `snapshot_period_open` | recompute of an open period | NET-NEW |
| 42 | 422 | `export_too_large` | rows above the cap, `{rowCount, maxRows}` | REUSE code, new rule set |
| 43 | 422 | `packet_too_large` | packet above `max_total_mb` | NET-NEW |
| 44 | 409 | `export_in_progress` | the same operation id still running (idempotent retry returns the first) | NET-NEW |
Also: 429 with `Retry-After` from the existing per-organization and per-client limiter (REUSE `RequestLimits.cs:26-53`); 400 for a key-like query parameter on API calls (REUSE `ApiKeyMiddleware`).

## 23. Process-step control check (Modeling Standard 7, check (d))
Every step of every process below has a row: the screen it is bound to, the control the step needs, and whether the control is present in THIS spec. The first pass found some "no" rows; each was fixed by adding the control to the screen registry (20.1), the behaviours or the data model, and the row now reads yes with the fix named in the last column. Steps by the system (jobs) are bound to the screen where the result is visible. Binding is REUSE of a registry screen unless stated (no process declares a screen the registry lacks).
### 23.1 KPI version draft and approve (process P-RPT-1)
| # | Step | Screen | Control | Present | Fix applied where the first pass said no |
|---|---|---|---|---|---|
| 1 | Find a KPI and read its definition | scr-kpi-library | Search, family filter, Open card | yes | |
| 2 | See the setting in force (version, effective date) | scr-kpi-library | Definition card | yes | |
| 3 | Find drafts waiting for approval | scr-kpi-library | Filter "Pending approval" with count chip | yes | filter and chip added (first pass had only the family filter); notification type `kpi_draft_pending` to holders of `reports.approve` other than the drafter (4.4, 24) |
| 4 | Start a draft | scr-kpi-version | New draft | yes | |
| 5 | Edit parameters, reason, effective date | scr-kpi-version | Parameter form | yes | |
| 6 | See the built formula text before saving | scr-kpi-version | Formula preview | yes | |
| 7 | Save the draft | scr-kpi-version | Save draft | yes | |
| 8 | Change a draft before approval | scr-kpi-version | Save draft (KV2) | yes | |
| 9 | Abandon a draft | scr-kpi-version | Discard draft (reason) | yes | KV5 added (first pass had no way out of a Draft) |
| 10 | Compare the draft with the version in force | scr-kpi-version | Compare versions | yes | |
| 11 | Approve (different person) | scr-kpi-version | Approve | yes | |
| 12 | Be told why Approve is unavailable | scr-kpi-version | Disabled reason "You drafted this version" | yes | |
| 13 | Date passed before approval | scr-kpi-version | Edit effective date then Save draft; error `kpi_effective_date_passed` | yes | message and path added |
| 14 | Edit a setting (overdue rule, basis, downtime rate, slow-mover days) | scr-kpi-settings | Save as draft (opens the same draft path) | yes | |
| 15 | See a pending setting beside the current one | scr-kpi-settings | Pending draft panel, Open pending draft | yes | panel added |
| 16 | New version takes effect without rewriting history | scr-kpi-trend | "Definition changed" tick, periods keep their version | yes | |
| 17 | See who changed what and when | scr-kpi-version | History tab; audit trail (REUSE audit screen, entity filter `kpi_definition`) | yes | |
### 23.2 Build and save a report (P-RPT-2)
| # | Step | Screen | Control | Present | Fix applied |
|---|---|---|---|---|---|
| 1 | Find a catalogue report | scr-rpt-catalog | Search, family filter | yes | |
| 2 | Run it and set filters | scr-rpt-viewer | Filter, Sort | yes | |
| 3 | Understand a hidden cost column | scr-rpt-viewer | Notice "Cost columns hidden for your role" | yes | |
| 4 | Start a builder report from what I am viewing | scr-rpt-viewer | Save as report (opens builder with the spec) | yes | |
| 5 | Choose a dataset | scr-rpt-builder | Choose dataset | yes | |
| 6 | Choose columns, filters, sort, group, aggregates, chart | scr-rpt-builder | Add column, Add filter, Add sort, Group by | yes | |
| 7 | See why a column is not offered | scr-rpt-builder | Line "n columns hidden for your role" | yes | line added (first pass omitted silently) |
| 8 | Preview with row count and as-of | scr-rpt-builder | Preview | yes | |
| 9 | Save with a name | scr-rpt-builder | Save report | yes | |
| 10 | Reopen and edit a saved report | scr-rpt-saved | Open (to builder) | yes | |
| 11 | Share by role or site | scr-rpt-saved, scr-rpt-builder | Share dialog (lists current shares, states "Viewers see only what their own access allows") | yes | current-shares list added |
| 12 | Unshare | scr-rpt-saved | Unshare | yes | |
| 13 | A viewer finds what was shared | scr-rpt-saved | Tab "Shared with me" | yes | |
| 14 | Drill from a chart or group to records | scr-rpt-viewer | Group drill | yes | |
| 15 | Schedule the saved report | scr-rpt-saved, scr-rpt-viewer | Schedule (opens scr-rpt-schedule-form) | yes | |
| 16 | Retire a report that has schedules | scr-rpt-saved | Retire dialog "Pause and retire" | yes | control added (first pass only refused) |
| 17 | Bring back a retired report | scr-rpt-saved | Copy as new | yes | |
### 23.3 Share a dashboard (P-RPT-3)
| # | Step | Screen | Control | Present | Fix applied |
|---|---|---|---|---|---|
| 1 | Open my dashboard | scr-rpt-home | Home | yes | |
| 2 | Take my own copy of the role default | scr-rpt-home | Make my copy | yes | |
| 3 | Create a custom dashboard | scr-rpt-dash-list | New dashboard | yes | |
| 4 | Add KPI, report and list tiles | scr-rpt-dash-edit | Add tile (picker) | yes | |
| 5 | Arrange tiles | scr-rpt-dash-edit | Move up, Move down | yes | move buttons named so the phone layout needs no drag |
| 6 | Remove a tile | scr-rpt-dash-edit | Remove tile | yes | |
| 7 | Save | scr-rpt-dash-edit | Save dashboard | yes | |
| 8 | Share by role or site | scr-rpt-dash-edit | Share dialog | yes | |
| 9 | See who it is shared with | scr-rpt-dash-edit | Share dialog list | yes | list added |
| 10 | Unshare | scr-rpt-dash-edit | Share dialog Unshare | yes | |
| 11 | A viewer finds shared dashboards | scr-rpt-dash-list | Tabs "Mine", "Shared with me", "Role defaults" | yes | tabs added (first pass had one flat list) |
| 12 | A viewer sees only what they may see | scr-rpt-dash-list, scr-rpt-home | Tile notices ("You cannot see this report", "Not available for your role") | yes | |
| 13 | Administrator edits a role default | scr-rpt-dash-edit | Mode "Role default" (`reports.administer`) | yes | |
| 14 | Retire a custom dashboard | scr-rpt-dash-list | Retire (reason), Pause and retire for schedules | yes | |
| 15 | Refuse retiring a protected dashboard | scr-rpt-dash-list | Disabled with reason (409 `dashboard_protected`) | yes | |
### 23.4 Scheduled delivery run (P-RPT-4)
| # | Step | Screen | Control | Present | Fix applied |
|---|---|---|---|---|---|
| 1 | Create a schedule | scr-rpt-schedule-form | Save schedule | yes | |
| 2 | Choose the source, report or dashboard, and kind (report delivery or executive summary) | scr-rpt-schedule-form | Source picker, Kind | yes | Kind control added for RPT-21 |
| 3 | Pick recipients and see who cannot receive it | scr-rpt-schedule-form | Recipient picker with access check | yes | |
| 4 | Set frequency, day, time, format | scr-rpt-schedule-form | Frequency, Day, Last day, Time, Format | yes | |
| 5 | Preview what I would receive | scr-rpt-schedule-form | Preview (row count, columns) | yes | |
| 6 | Test it | scr-rpt-schedule-form | Send now to me | yes | |
| 7 | Pause, resume, retire | scr-rpt-schedules | Row actions | yes | |
| 8 | The job claims the run and builds each recipient's content | scr-rpt-deliveries | Run and status columns, filter by schedule | yes | run column added so a run is traceable |
| 9 | A recipient who lost access is skipped and logged | scr-rpt-deliveries | Skipped row with reason | yes | |
| 10 | The owner learns recipients were dropped | scr-rpt-schedules | "n recipients dropped" chip and notification `report_schedule_recipient_dropped` | yes | chip and notification added (first pass had only the log) |
| 11 | The recipient is told and opens the content | scr-rpt-deliveries | Tab "Delivered to me" (any `reports.view` holder; own rows), Open, Download | yes | tab added: a recipient without the log permission had nowhere to open the link |
| 12 | Download the CSV (access re-checked) | scr-rpt-deliveries | Download | yes | |
| 13 | Open the print view | scr-rpt-viewer, scr-rpt-exec-summary | Print view | yes | |
| 14 | The owner sees the last result | scr-rpt-schedules | Last run, rows, status | yes | |
| 15 | An administrator reviews all deliveries | scr-rpt-deliveries | Filters: schedule, recipient, status, date | yes | |
| 16 | Export the log | scr-rpt-deliveries | Export CSV | yes | |
| 17 | A missed run is not replayed | scr-rpt-schedules | Next run shows the next future slot after Resume | yes | |
### 23.5 Threshold alert (P-RPT-5)
| # | Step | Screen | Control | Present | Fix applied |
|---|---|---|---|---|---|
| 1 | Set or see the target | scr-kpi-targets | Set target, "No target set" | yes | |
| 2 | Define an alert rule | scr-kpi-alerts | New alert rule (KPI, site, comparison, threshold or target, cooldown, recipients) | yes | |
| 3 | See the current value against the threshold while defining it | scr-kpi-alerts | Current value and as-of beside the threshold | yes | added (first pass had no feedback) |
| 4 | Pause, resume, retire | scr-kpi-alerts | Row actions | yes | |
| 5 | The job evaluates and records a firing | scr-kpi-alerts | History tab | yes | |
| 6 | The recipient is notified | notification (REUSE notification center) | Link to scr-kpi-trend | yes | |
| 7 | See the threshold on the trend | scr-kpi-trend | "Show alert threshold" line | yes | control added |
| 8 | Change a threshold | scr-kpi-alerts | Edit | yes | |
| 9 | See why an alert did not fire (cooldown, recovery) | scr-kpi-alerts | History tab with `suppressed` flag | yes | flag shown (first pass hid suppressed firings) |
### 23.6 Export (P-RPT-6)
| # | Step | Screen | Control | Present | Fix applied |
|---|---|---|---|---|---|
| 1 | Run the report or list | scr-rpt-viewer | Filter | yes | |
| 2 | Export CSV | scr-rpt-viewer | Export CSV | yes | |
| 3 | Too many rows | scr-rpt-viewer | Inline error `export_too_large` with "Narrow the filter" | yes | |
| 4 | A large export runs in the background | scr-rpt-viewer | Panel "Export status" | yes | panel added (first pass had no place to see it) |
| 5 | Cancel a queued export | scr-rpt-viewer | Cancel export | yes | control added |
| 6 | Download the finished file | scr-rpt-viewer | Download (requester only) | yes | |
| 7 | Print view | scr-rpt-viewer | Print view | yes | |
| 8 | Export the KPI library | scr-kpi-library | Export CSV | yes | |
| 9 | Export a list in another module | the module's own list screen (scr-prt-*, scr-po-*, scr-ven-* and others, REUSE) | Export CSV (migrated to the writer, 15.4) | yes | |
| 10 | Request an audit packet | scr-rpt-packet | Request packet, Without attachments | yes | |
| 11 | Follow the packet job | scr-rpt-packet | Job status | yes | |
| 12 | Download the packet | scr-rpt-packet | Download | yes | |
| 13 | See what was exported | audit trail (REUSE `features/audit/audit.ts`) | Entity filter `export` | yes | |
All rows read yes after the fixes; no "no" remains.

## 24. Integration seams (stated so nothing is silent)
| Seam | Detail | Tag |
|---|---|---|
| Other modules | read through `AppDbContext` and the `reporting.v_*` views only; no module's implementation referenced (`ModuleReferenceTests`) | REUSE rule, NET-NEW module |
| `IAccessEvaluator` | `ForUserAsync(userId)` for per-recipient and per-alert-recipient evaluation (`AccessContracts.cs:223-227`) | REUSE |
| `INotifier` and outbox | in-app notification plus enqueued email; new types `kpi_alert_fired`, `report_delivered`, `report_schedule_recipient_dropped`, `kpi_draft_pending` in `system-seed.json` `notification_types` and `notification_templates`; users only; sandbox organizations mark outbox rows suppressed (D19) | REUSE, NET-NEW types |
| `IFileService` | delivered CSV, queued exports, packets; retention stamped (`IRetentionStamper`); content-type safe names | REUSE |
| Worker | `KpiSnapshotJob`, `ReportScheduleJob`, export and packet kinds in `OrganizationJobs.RunCycleAsync`; each job in its own unit of work and catch; advisory lock per org; heartbeat | NET-NEW jobs on REUSE loop (`Hosting/OrganizationJobs.cs:31-60`, `Worker/Program.cs`) |
| `IApprovalPolicy.EnsureSeparateApprover` | KPI version approval | REUSE (`ConfigContracts.cs:40-44`) |
| `RuleLookup`, `RuleGoverned` | rule data, literal ban | REUSE |
| Audit | `IAuditWriter`, `ReportingEvents`, registry test | REUSE pattern |
| Retention | record types, legal hold, purge job, `tg_guard_retention_delete` | REUSE |
| Imports | template `kpi_targets` (targets and budgets) through `IImportTemplate`; `import_template_target_kind_check` widened in M069 (last widened M066) | REUSE framework, NET-NEW template |
| Scheduling | `pm_cycle`, `pm_kpi_definition`, `scr-pm-compliance` shows the computed percentage | REUSE, EDIT |
| Assets | `asset_status_event`, `downtime_cost_rate`, `CostOfOwnership.cs` definitions kept next to arithmetic (no second derivation); `DataQuality` kinds | REUSE |
| Work | frozen cost columns, closeout, clocks; no change to cost roll-up here (scrap-return fix is CO-R6-1) | REUSE |
| Inventory and Purchasing | ledger, `stock_balance`, `part_cost`, orders, receipts; export migration (15.4) | REUSE |
| Platform D16 to D20 | API read endpoints `/api/v1/reports/...` with scopes `reports.view` and `reports.export` (no cost columns); webhook event `kpi.alert` consumed by D17 outbox when built; BI views and `ww_reporting` role (D27, no cost, no personal data, installed mode); sandbox watermark "SANDBOX" on print view and CSV file name; onboarding unaffected | cited, owned by platform entries |
| Egress | none added: no HttpClient, no PDF library, no chart library; the OpenAPI package decision is D16/D25 | REUSE guard (`NoEgressAndNoLicenceTests`) |
| Demo | steps for Home dashboard, a catalogue report, a saved report, a KPI version approval and a schedule delivery appended by the Developer in R4 (copy avoids the banned words) | REUSE demo pattern |

## 25. Traceability
| Row | Priority | Built here | Sections | Screens |
|---|---|---|---|---|
| RPT-01 Standard report catalog | Must | yes (30 reports) | 13 | scr-rpt-catalog, scr-rpt-viewer |
| RPT-02 Basic report builder | Must | yes | 8 | scr-rpt-builder, scr-rpt-saved |
| RPT-03 Scheduled delivery, delivery log | Should | **PARTIAL (RS3, RS4): no PDF, email enqueued, link not attachment**; schedule, recipient check, log built | 10 | scr-rpt-schedules, scr-rpt-schedule-form, scr-rpt-deliveries |
| RPT-04 Threshold alerts | Should | yes; email PARTIAL where no mail server | 5 | scr-kpi-alerts |
| RPT-05 Respect site and role | Must | yes | 2, 11, 16 | all |
| RPT-06 No tier gating | Must | yes | 16 note 7 | all |
| RPT-07 Live lists, cached analytics, as-of | Must | yes (snapshots, no cache layer) | 6 | scr-kpi-trend, tiles |
| RPT-08 KPI definition library | Must | yes | 4, 12 | scr-kpi-library, scr-kpi-version |
| RPT-09 Work-management KPIs | Must | yes | 12.1 | tiles, scr-kpi-trend |
| RPT-10 Asset and reliability KPIs | Must | yes | 12.2 | tiles, scr-kpi-trend |
| RPT-11 Cost KPIs | Should | yes (cost gate) | 12.3 | tiles, scr-rpt-viewer |
| RPT-12 Inventory KPIs | Should | yes | 12.4 | tiles |
| RPT-13 Overdue rule and basis as settings | Must | yes | 4.4, 17 | scr-kpi-settings |
| RPT-14 Targets and trend | Must | yes | 5, 6 | scr-kpi-targets, scr-kpi-trend |
| RPT-15 Compliance reports | Must | **PARTIAL**: permit log "not set up" | 14.1 | scr-rpt-compliance |
| RPT-17 Audit packet | Must | **PARTIAL (RS4)**: core record, ZIP of HTML, CSV, JSON, attachments; packs follow | 14.3 | scr-rpt-packet |
| RPT-18 Data-quality dashboard and report | Must | yes | 14.2 | scr-rpt-dq |
| RPT-19 Role dashboards editable | Must | yes | 9 | scr-rpt-home, scr-rpt-dash-edit |
| RPT-20 Operations leader page | Should | yes | 9.2 | scr-rpt-ops-leader |
| RPT-21 Monthly executive summary | Should | **PARTIAL**: print view plus recorded delivery | 10.5 | scr-rpt-exec-summary, scr-rpt-schedule-form |
| RPT-22 Custom dashboards | Must | yes | 9 | scr-rpt-dash-list, scr-rpt-dash-edit |
| RPT-23 Export to CSV and PDF | Must | **PARTIAL (RS4)**: CSV and print view | 15 | scr-rpt-viewer |
| RPT-24 API and views for BI | Must / Should | API read endpoints and CSV here; API policy and views in platform entries (D16, D27; views installed mode only: PARTIAL by ruling) | 24 | scr-api-docs |
| RPT-27 Budgets | Should | yes | 7 | scr-rpt-budgets |
| PLT-29, 30, 31, 32, 54 | Must / Should | platform entries; seams only here | 20.3, 24 | scr-api-docs, scr-wh-subscriptions, scr-imp-catalog, scr-sbx-operator, scr-wiz-onboarding |
| CO-R6-6 K244 streaming, CSE-R5-48 | carry-over | yes | 15 | existing export routes |
Count: 29 S5 rows (19 Must, 10 Should); 24 are built or extended here (RPT rows 24 incl. RPT-24 API half), 5 platform rows are seams here. Non-S5 and out of scope: RPT-16, RPT-25, RPT-26.

## 26. Persona lenses, rulings for Scott and spec-accuracy notes
### 26.1 Persona lenses (AI personas, not experts; no certification claims)
| Persona | Lens applied | Tag |
|---|---|---|
| Raymond Guidry (operations leader) | "what decision does this change?": 12-tile cap, definition one tap away, no number without its definition; edge cases tested: site with no budget (not set up), KPI with no target (trend only), month with no closed orders (No data), site that changed overdue rule (definition tick), multi-site rollup across time zones (site-local days) | [V] persona file read in grounding_B; [SME] |
| Marcus Delacroix (planner) | schedule compliance and PM compliance show the grace and basis beside the number; late-entry repair pass keeps yesterday's number honest | [SME] |
| Anil Raman (reliability) | MTBF and MTTR use failure-occurred time, not open and close dates; unknown failure time excluded and counted; minimum failures | [SME]; formulas [INF] to confirm |
| Gwendolyn Hebert (storeroom) | stock value average-based and explained; slow-mover days a setting; fill rate by issue line | [SME] |
| Walter Fontaine (safety and records) | compliance reports are record-keeping aids; packet with hashes; permit log honestly "not set up" | [SME]; no compliance claim |
| Priya Nair (platform and security) | recipient-evaluated delivery, no cost for keys, cross-org negative controls, no operator path | [SME] |
| Rosalie Thibodeaux (technician) | own-data Home tiles only | [INF] |
### 26.2 Rulings for Scott (conservative option built; autonomous; reversible before build)
| # | Ruling | Option taken | RS |
|---|---|---|---|
| R-RP1 | Report access | necessary not sufficient; cost columns absent; API keys never see costs (RS1) | RS1 |
| R-RP2 | KPI definition and setting changes | different approver, no small-site exception, effective from a future date (RS2) | RS2 |
| R-RP3 | Scheduled delivery | recipients are users, evaluated each send, link not attachment, email enqueued only (RS3) | RS3 |
| R-RP4 | PDF | none; print view and CSV (RS4) | RS4 |
| R-RP5 | Exports | `reports.export` plus the source verb, audited, capped at 50 000 (to confirm), streamed (RS5) | RS5 |
| R-RP6 | Retention | versions, targets, snapshots, saved objects, schedules retained; delivery log 400 days; export and packet files 30 days (to confirm) (RS9) | RS9 |
| R-RP7 | Defaults | every formula, threshold, budget and cap is an orchestrator default to confirm (RS12) | RS12 |
| R-RP8 | "Own dashboard only" | built as the catalogue-access rule (BR-RPT-05) instead of a new mechanism | RS1 |
| R-RP9 | Budget and cost-KPI visibility | needs `view_costs` at the site (conservative; budgets are cost data) | RS1 |
| R-RP10 | Legal-hold report | `records.view` at all sites (organization-wide, sensitive) | RS1 |
| R-RP11 | PM compliance definition | the existing PM definition path stays the only path for grace and counting; it gains the different-approver step (proposed change section to the PM spec, to confirm) | RS2 |
| R-RP12 | Alert and delivery notices | no cost or rows in any notification body | RS1 |
### 26.3 Spec-accuracy notes (where this spec reads or differs from the addendum or grounding; stated, none silent)
| # | Note |
|---|---|
| SA-1 | scope.md says 29 rows all Must; phase file has 19 Must and 10 Should (grounding_B 1). All 29 are taken, Must first; this spec follows the addendum. |
| SA-2 | K244 is stale for the cap (K253). What remains is in-memory building. The dead `LowStockAsync` is in `Modules.Purchasing/PurchasingNotices.cs:62-79` (a notice method with no caller; grounding_C), not in an export path. |
| SA-3 | D4 puts every KPI in `kpi_definition_version`, but `pm.compliance` already has `app.pm_kpi_definition` with its own save path that has NO second approver (`PmGeneratorReads.cs:139-143`). This spec points the reporting version at it and proposes adding the different-approver step there (R-RP11). |
| SA-4 | RPT-09 asks for a "mixed rules" label across sites. One KPI version applies to the whole organization at a time, so a "mixed rules" rollup cannot occur; a "definition changed" tick marks a version change. A per-site override is not built. |
| SA-5 | Two export cap behaviours exist on disk: Run 5 refuses above the cap, Run 4 planning CSV truncates with a header. Reporting follows the refusal; planning CSV is left as is and listed. |
| SA-6 | grounding_B RPT-07 default (15 minute cache with keys) is NOT built; D5 uses snapshots and live reads only. |
| SA-7 | D21 lacks names for alert, budget, recompute and dashboard share (six added) and has no schedule edit name (edits ride on `reporting.schedule.created` with kind `edited`). Flagged for confirmation; the registry test counts 26 names. |
| SA-8 | D2 "Storeroom and Technician view (own dashboard only)" has no mechanism in the verb model; read as BR-RPT-05. |
| SA-9 | Packet test record: the addendum (20 events, 5 attachments) is binding; grounding_B proposed 200, 50 and 10 as a larger case, kept as a stretch test. |
| SA-10 | D7 and D8 call the downtime rate a KPI setting; an effective-dated `downtime_cost_rate` table already exists (AST-29, `CostOfOwnership.cs`). The KPI parameter chooses the SOURCE (asset rate or flat); the table remains the home of the rates. |
| SA-11 | The `all` snapshot would leak sites a viewer cannot see; the rule in 6.3 derives a viewer's rollup from visible site rows (not in D5, added under RS1). |
| SA-12 | A recipient of a delivery who is a Technician or Storeroom user needs somewhere to open it: the "Delivered to me" tab on `scr-rpt-deliveries` needs `reports.view` only (an exception to BR-RPT-05, stated in 23.4). |
| SA-13 | Tables added beyond D11 and D12 for sharing and run claims: `report_share`, `report_schedule_recipient`, `report_schedule_run`, `kpi_alert_recipient`, `kpi_alert_firing`, `dashboard_tile` (children, no new aggregate screens). Table count is 16. |
| SA-14 | Verified by reading: `HomePage` is a card page, no chart library, no OpenAPI, no scheduler, no cache layer (grounding_A). Not verified in this task: the exact list of existing qualification tables (ds_qualifications is `[U]`), the planning availability source for `wo.labor_utilization` (`[U]`), and the work and request export files' gate (`[U]`). |
