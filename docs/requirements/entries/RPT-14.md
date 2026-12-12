---
id: RPT-14
title: "Targets and trend (customer-set, effective-dated targets; trend from snapshots with the target line)"
module: "Reporting and KPIs (RPT) - targets and trend"
priority: Must
phase: run6
slice: S5
status: Closed
resolved: 2026-11-10
resolution: "Run 6 R1 (1bb6b03, 113cd34), R2 and R3: targets, history, trend with the target line, RAG from rule data, K296/K297 window rules green. PARTIAL (written reason): AC8 \"clear a target\" is not built because the effective-dated model replaces it (a new target ends the previous one; an empty window never applies); asset-class targets answer 422 scope_not_supported (F-20). Both listed for Owner. Disposition: resolved with the partial items above."
progress: "Run 6 R1 built (commits 1bb6b03 and the R1b commit): R1 scope green; the acceptance items that depend on later rounds (dashboards, R2 calculators, exports) stay open and are listed in dev_status.md R1 section."
source: "Business_Requirements/cmms-business-requirements-G-reporting-and-kpis.md RPT-14 (G:29), cmms-phase-assignment.md:250; Runs/Run6/work/grounding_B.md RPT-14, section 2 (DG2, Raymond edge cases); Addendum Run 6 D5, D8, D9, D21, D22, D23"
parent: "RPT-14 (Module G, DG2). Round R1. Consumed by RPT-04 (threshold alerts), RPT-19/20/21 (dashboards, summaries)."
decisions: ["Addendum D5", "Addendum D8", "Addendum D9", "Addendum D21", "Addendum D22", "Addendum D23", "RS1", "RS9", "RS12"]
owner-overlap: "RPT-07 (snapshots are the trend source), RPT-08 (direction, version markers), RPT-05 (access), RPT-04 (alert rules reuse targets), RPT-19/20 (tiles show RAG), RPT-27 (budgets are separate: money entered per site and period)"
screens: ["scr-kpi-targets", "scr-kpi-trend"]
components: ["kpi_target", "KpiTargetService", "KpiTrendService", "SvgLineWithTarget (lazy component, no chart library)", "rule data reporting.rag"]
---

# RPT-14 - Targets and trend

## Requirement

Source text (Module G, Must): targets are entered by the customer per KPI, site and asset class; the product shows the trend and the target; it makes no benchmark claims (DG2). No default targets exist. Edge case (Raymond): a KPI with no target shows the trend only.

**Table `kpi_target` (Addendum D9, D22; migration M069 or later).** Columns: org_id, id, kpi_definition_id, site_id (null = whole tenant), target_value (numeric, in the KPI's unit), direction (`higher_is_better` | `lower_is_better`, copied from the definition at set time), effective_from (site-local date), cleared (boolean), note (optional, 500 characters), set_by, set_at. APPEND-ONLY: grants SELECT and INSERT; no UPDATE, no DELETE. Changing a target inserts a new row; "clear target" inserts a row with `cleared = true`. The target in force for a period is the row of that (KPI, site) with the latest `effective_from` on or before the period end; a site row wins over the tenant row for that site. D22 pattern: composite key (org_id, id) with UUIDv7, FORCE row-level security `ww_tenant_isolation`, `SchemaCatalogExtras` entry, data dictionary regenerated, migration lock hash, Isolation class with `NC1_` and `NC2_`.

**Effective dating, stricter than the source (RS).** `effective_from` may not be in the past (the same rule as KPI versions): a target never rewrites the RAG status of a period already reported. Consequence stated on screen: a first target shows its line from its effective date on, and earlier periods show "No target in force".

**Asset class (spec-accuracy note, PARTIAL).** The requirement keys targets by KPI, site and optional asset class. Addendum D9 and the snapshot grain of D5 carry site only, and no snapshot has an asset class column. Asset class targets are therefore NOT built in Run 6: the API refuses an `assetClassId` with 422 `scope_not_supported` and the screen shows "Targets by asset class: not available yet". Listed for the Gate 5 package; the column can be added later without rewriting rows (nullable `asset_class_id`).

**Trend (Addendum D5, D9).** scr-kpi-trend draws a KPI over time from `kpi_snapshot` rows (RPT-07), per site or tenant roll-up, default window 12 periods, selectable up to 60, grain from the KPI (day or month). The chart is a small hand-written lazy SVG component (line with a stepped target line, sparkline and bar are the same component family, D23; no chart library; initial bundle not raised). Every chart has a table of the same values beneath it (period, value, numerator, denominator, target, status, definition version) and the `.ww-asof` label (computed_at of the newest point). Rules the trend obeys:
- A period with no snapshot, or a month with no completed work orders, is a GAP with the text "No data" in the table, never 0 and never 100 percent.
- A change of definition version inside the window shows a marker "Definition v3 from 2026-12-01" and the label "mixed rules" when a roll-up spans versions or settings (RPT-08, RPT-13).
- Without a target in force the chart shows the trend only and the status column says "No target set".
- A tenant roll-up is shown only to a caller whose source verb covers all sites; otherwise the trend is the sum of the caller's sites ("your sites", RPT-07) and tenant-wide targets are not drawn on it.
- Phone layout at 320 px: the chart scales to the width, the table below scrolls inside its own container, labels never overlap.

**RAG status (Addendum D9).** From rule data, no literal thresholds in code: `reporting.rag` `amber_band_percent` (default 10, to confirm, RS12). For `higher_is_better`: Green when value is at or above the target; Amber when below the target by no more than the band (value at or above target x (1 - band)); Red otherwise. For `lower_is_better` the mirror. Status is shown as an icon plus a word (UI Standard 9.3), never colour alone. No target means no status. No benchmark, industry average or "typical" value appears anywhere (DG2).

**Setting a target (scr-kpi-targets).** A list of KPIs with the target in force per site, a form to set or clear a target, and the history of changes. Permissions (D8, RS): `reports.edit` AND the KPI's source verb at that site (for a tenant-wide target, at all sites): stricter than D8's wording, so a person cannot steer a figure they may not see. No second approver for targets (D8: targets are edited with `reports.edit`, audited); the KPI definition and settings keep the different-approver rule (RPT-08, RPT-13). Every change is audited `reporting.kpi.target_set` with old value, new value, scope, effective date and note (a clear is the same event with `cleared` true).

**REUSE (confirmed paths):** `kpi_snapshot` and the version resolver (RPT-07, RPT-08), `RuleLookup`, `IAuditWriter`, `.ww-kpi` tile CSS (`frontend/src/styles/ww.css:113-115`), `.ww-asof` (`ww.css:312`), the table conventions of UI Standard 9.3 (sort, row count, friendly dates, empty states). **NET-NEW (grounded: no chart library, no target store found by chart, d3, echarts, target in `frontend/src` and `backend/src`; `pm_target` exists in Scheduling but is a PM trigger table, not a KPI target):** `kpi_target`, the two services, the two screens under the ONE lazy parent route `reports`, the SVG component, the `reporting.rag` rule seed entry.

**Audit and retention (D21, RS9).** `reporting.kpi.target_set`; record type `kpi_target` retained, no purge; no DELETE grant.

## SME lens notes

AI persona lenses, not experts; no benchmark claims. Tags: [V] read, [SME], [INF], [U].
- Raymond Guidry [SME]: "what decision does this chart change?"; a target and a status make a trend decidable, a bare line does not; a KPI with no target must say so [V persona via grounding_B].
- Marcus Delacroix [SME]: the planner wants the schedule-compliance target visible beside the number; in the baseline the planner only views it (D2 gives reports.edit to the Administrator only) [INF].
- Anil Raman [SME]: the trend must show the definition version change as a marker, not as a jump he has to explain [INF].
- Walter Fontaine [SME]: targets are the customer's own numbers; the product supplies none [V DG2].
- The 10 percent amber band, the 12 and 60 period windows and the no-backdating rule are orchestrator defaults to confirm [U].

## Acceptance

### RPT-14-AC1: Set a site target and see it on the trend
- **Given** the schedule-compliance KPI (higher is better), Site A snapshots for 12 months, and a user with reports.edit (the baseline Administrator, or a custom role) and the source verb at Site A
- **When** that user sets a target of 95 percent effective 2026-12-01 with a note
- **Then** one `kpi_target` row exists, `reporting.kpi.target_set` is audited with old (none), new (95), scope Site A, effective date and note, the trend draws the target line from 2026-12-01, earlier periods show "No target in force", and the table lists target and status per period

### RPT-14-AC2: No target means trend only
- **Given** a KPI with no target in force for Site B
- **When** the trend and tile are read
- **Then** the chart shows the line only, the status column says "No target set", no RAG icon is shown, and no benchmark text appears

### RPT-14-AC3: Effective dating, no backdating (negative)
- **Given** a target of 95 effective 2026-12-01
- **When** a user sets 97 effective 2026-11-01 (past), then 97 effective 2027-01-01
- **Then** the past date is refused with 422 `effective_from_past` and nothing is stored, the second is accepted, periods ending before 2027-01-01 keep the 95 line and status, and later periods use 97 (a stepped line)

### RPT-14-AC4: RAG from rule data, both directions
- **Given** amber band 10 percent, a higher-is-better KPI with target 95 and values 96, 90 and 80, and a lower-is-better KPI (MTTR hours) with target 10 and values 9, 10.5 and 12
- **When** statuses are computed
- **Then** the first KPI reads Green, Amber (90 is at least 85.5), Red; the second reads Green, Amber (10.5 is at most 11), Red; each shows an icon plus a word; the band comes from rule data (changing the rule value changes the result; no literal in code)

### RPT-14-AC5: Permission and site (negative)
- **Given** a user with reports.view only, a user with reports.edit but no source verb at Site B, and a user with reports.edit and the source verb at Site A only
- **When** each tries to set a Site B target, and the third tries a tenant-wide target
- **Then** the first gets 403, the second gets 404 for Site B (not in view), the third is refused the tenant-wide target (403, needs all sites), and nothing is stored

### RPT-14-AC6: Gaps, version marker and window
- **Given** a 12-month window with one month missing a snapshot, a month with no completed work orders and a definition version change on 2026-12-01
- **When** the trend is read, then the window is changed to 60 periods
- **Then** the missing month and the empty month are gaps with "No data" (not 0, not 100), a marker "Definition v2 from 2026-12-01" and the label "mixed rules" appear where a roll-up spans versions, the table has the version column, and 60 is the maximum accepted window (61 answers 422)

### RPT-14-AC7: Site-limited caller and roll-up
- **Given** a user with the source verb at Site A only, a tenant-wide target, and a Site A target
- **When** the user reads the trend
- **Then** the series is the user's own site (labelled "your sites"), the Site A target is drawn, the tenant-wide target is not drawn, and a direct request for Site B's trend answers 404

### RPT-14-AC8: Clear a target
- **Given** a target in force
- **When** an editor clears it with an effective date in the future
- **Then** a row with `cleared = true` is inserted and audited, the line ends at that date, earlier periods keep it, and the history list shows both rows (no row is changed or deleted)

### RPT-14-AC9: Asset class is not supported (PARTIAL)
- **Given** a request that carries an `assetClassId`
- **When** a target is set
- **Then** it answers 422 `scope_not_supported`, the screen text says asset class targets are not available yet, and no row is stored

### RPT-14-AC10: Append-only and isolation
- **Given** organizations A and B and ww_app
- **When** an UPDATE or DELETE of a target row is attempted, and a user of B requests A's target id
- **Then** the UPDATE changes 0 rows and the DELETE is refused (no grant), B gets 404 with the missing-record body, and the `NC1_` and `NC2_` negative controls leak on a copy without RLS as designed

### RPT-14-AC11: Phone layout
- **Given** scr-kpi-trend at 320 px
- **When** a user opens a 12-period trend
- **Then** the chart fits the width without horizontal scroll, the values table scrolls inside its own container, and the as-of label stays visible

## Out of scope here

Threshold alerts and recipients (RPT-04, R3); budgets (RPT-27); asset class targets; benchmark values; the KPI compute code (R2).

## Open questions

- Spec-accuracy note: asset class dimension omitted (above). Also `kpi_target.direction` duplicates the definition's direction on purpose so a later definition change never flips an old target's meaning.
- Whether a Supervisor may edit targets for their own sites (grant has `reports.edit` only for Administrator and none of the baseline roles in D2: only the Administrator edits today; confirm with Owner).

## Test notes

unit: target-in-force lookup, RAG both directions, stepped line points, window bounds. integration: every AC, append-only grants, audit payload, site and verb checks. structural: Isolation class for `kpi_target`, event name registered, rule data used for the band (no literal), no chart library dependency. frontend: SVG component at 320 px, table beside the chart, `data-ww-form` names on the target form.
