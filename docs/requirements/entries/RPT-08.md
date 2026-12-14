---
id: RPT-08
title: "KPI definition library (versioned definitions, different-person approval, version on every result)"
module: "Reporting and KPIs (RPT) - KPI definitions"
priority: Must
phase: run6
slice: S5
status: Closed
resolved: 2026-11-09
resolution: "Run 6 R1 (1bb6b03, 113cd34) and R2 (2d5e314, R2b commit): the R1-scope ACs plus the carried R2 ACs (RPT-08 AC4 mixed rules, AC6 excluded counts; RPT-13 AC4-7 settings drive the KPIs) green. Disposition: resolved, integration and E2E verified."
progress: "Run 6 R1 built (commits 1bb6b03 and the R1b commit): R1 scope green; the acceptance items that depend on later rounds (dashboards, R2 calculators, exports) stay open and are listed in dev_status.md R1 section."
source: "Business_Requirements/cmms-business-requirements-G-reporting-and-kpis.md RPT-08 (G:23), cmms-phase-assignment.md:244; Runs/Run6/work/grounding_B.md RPT-08 and sections 2, 5, 6; grounding_A.md sections 2.1, 3.3; Addendum Run 6 D4, D7, D8, D21, D22"
parent: "RPT-08 (Module G). Round R1 foundation: consumed by RPT-09 to RPT-14, RPT-04, RPT-19, RPT-20, RPT-21."
decisions: ["Addendum D4", "Addendum D7", "Addendum D8", "Addendum D21", "Addendum D22", "RS2", "RS9", "RS12", "DG2 (decision register)"]
owner-overlap: "RPT-13 (settings are KPI version parameters), RPT-14 (targets keyed to a definition), RPT-07 (snapshots carry the version), RPT-09 to RPT-12 (the KPI sets; compute code in R2), PMS-11 and PM compliance (pm_kpi_definition stays the source for the PM compliance parameters), PLT-22 (imported flag)"
screens: ["scr-kpi-library", "scr-kpi-version"]
components: ["kpi_definition", "kpi_definition_version", "KpiDefinitionService", "KpiFormulaText (built from parameters)", "KpiVersionResolver", "ReportingEvents", "system-seed.json kpi_definitions", "TenantBaselineUpgrades (copy per org)"]
---

# RPT-08 - KPI definition library

## Requirement

Source text (Module G, Must): each KPI has a definition with name, formula, inclusion and exclusion rules, time basis, version and source note; the definition shows on every KPI card and report; changes are logged; each definition is versioned and results are snapshotted by definition version so a changed rule never silently restates history; imported records are excluded from KPIs by default and counted only when an administrator includes them, shown on the card (DG2: formula, inclusion rules and time basis on screen, targets customer-set, no benchmark claims).

**What is built (Addendum D4, D7).**
1. `kpi_definition` (code, name, family, unit, direction up|down|none (amendment A3; none = no RAG and no target, Run 6 R2 orchestrator ruling), grain, source note) and APPEND-ONLY `kpi_definition_version` (version number per KPI, `parameters` jsonb typed per KPI code, `formula_text`, `effective_from`, status, created_by, approved_by, approved_at). Both tables follow D22: composite key (org_id, id) with UUIDv7, FORCE row-level security with `ww_tenant_isolation`, no DELETE grant, row-version trigger where mutable, a `SchemaCatalogExtras` entry, data dictionary regenerated, migration lock hash, an Isolation class with `NC1_` and `NC2_` for each table (migration M069 or later, Developer numbers it; applied M001 to M068 stay frozen).
2. The formula text is BUILT from the saved parameters by the same code that computes (the `PmKpi.FormulaText` pattern, `Wrenchwell.Modules.Scheduling/PmRules.cs:38-69`: "a KPI computed differently from its displayed definition is a Tier 1 finding"). A parameter set that has no text builder cannot be saved. Compute code is deterministic and `[RuleGoverned]` (no literal thresholds in code; the `[RuleGoverned]` attribute exists, e.g. `Identity/Qualifications.cs:20`), reads its parameters from the version in force at the period end, and every result carries the definition version number.
3. Platform defaults are seeded from `system-seed.json` (new key `kpi_definitions`, version 1, status Approved, effective at seeding) and copied per organization by `TenantBaselineUpgrades` (`Wrenchwell.Hosting/TenantBaselineUpgrades.cs`), the same route as new permission areas. The library lists the D7 set: backlog, overdue, schedule_compliance, pm_compliance, planned_vs_reactive, reopen_rate, first_time_completion, mttr, mtbf, availability, cost_per_asset, downtime_cost, stock_value, inventory_turns, stockout_count, fill_rate, slow_movers, budget_vs_actual. The compute code for each arrives with its own entry in R2 (RPT-09 to RPT-12, RPT-27); until then the library row shows "Definition only, not yet computed" (never a zero). All default formulas are "orchestrator default, to confirm with a practitioner" (RS12).
4. PM compliance REUSES `app.pm_kpi_definition` (`PmKpiDefinitionVersion`, `Data/HandWritten/Run4PmGeneration.cs:67`, append-only, versioned per org; `pm_cycle.kpi_definition_version` already snapshots it). The library row for pm_compliance points at that version and shows its `FormulaText`; the parameters are not duplicated (one truth). `PmKpi` is `internal` to Scheduling and Reporting may not reference another module's implementation (`ModuleReferenceTests`), so Scheduling exposes the saved text through a small read in its Contracts (NET-NEW, Developer).
5. Inclusion rules: records with `kpi_excluded` are always excluded; imported records (`work_order.imported`) are excluded by default and counted only when the version parameter `include_imported` is true; every card states "N records excluded (imported 12, excluded flag 3)". Unknown or missing values are excluded and counted, never treated as 0 (cost KPIs: parts cost before the cutover is "not available", `CloseoutService.cs:894-906`).
6. Screens: scr-kpi-library (list by family: name, current version, effective from, status, "Definition" link, count of excluded records, as-of) and scr-kpi-version (parameters form, formula preview built live from the parameters, effective-from date, Submit for approval, Approve, Reject with reason).

**State table, KPI definition version.**

| From | To | Who | Rule |
|---|---|---|---|
| (none) | Draft | `reports.administer` (RS: stricter than create) | effective_from today or later (never in the past); one open Draft per KPI; audited `reporting.kpi.version_drafted` with the parameters |
| Draft | Approved | `reports.approve` by a DIFFERENT person than created_by (`IApprovalPolicy.EnsureSeparateApprover`, fixed, not switchable, also through a delegation) | effective_from still not in the past at approval time (else 409, redate by a new draft); audited `reporting.kpi.version_approved` with old and new parameters |
| Approved | Superseded | system, when the next Approved version becomes effective | audited `reporting.kpi.version_superseded` |
| Draft | Superseded (rejected) | `reports.approve` (any holder other than the creator) with a reason of 3 to 500 characters | never in force; audited `reporting.kpi.version_superseded` with the reason |

Immutability: parameters, formula text, effective_from and version number never change after insert (a trigger rejects an UPDATE of those columns, error class WW003 as in the receipt-line rules); only status, approved_by, approved_at and superseded_at change, only along the table above. A wrong draft is rejected and a new one is drafted.

**Version in force.** For a result of period P the version is the Approved version with the latest `effective_from` on or before the period end date in the site time zone. A new version never rewrites a stored snapshot (RPT-07 owns snapshots; this entry owns the version lookup). A roll-up across sites that used different versions or settings is labelled "mixed rules" with the version list.

**REUSE (confirmed paths):** `pm_kpi_definition` and `PmKpi.FormulaText` (Scheduling), `IApprovalPolicy.EnsureSeparateApprover` (`Wrenchwell.Modules.Config.Contracts/ConfigContracts.cs:44`, used e.g. `Inventory/InventoryAdmin.cs:165`), `RuleLookup` and `[RuleGoverned]`, `IAuditWriter`, the baseline-upgrade route, the `.ww-kpi`, `.ww-kpi-val`, `.ww-kpi-def` tile classes (`frontend/src/styles/ww.css:113-115`) and `.ww-asof` (`ww.css:312`). **NET-NEW (grounded by search "Reporting", "Kpi", "Analytics": no Reporting module exists):** the Reporting module and contracts project (D1), the two tables, the seed key, the service, both screens under the ONE lazy parent route `reports` (D23), the `reports` area rows are RPT-05.

**Permissions (D2, RS).** `reports.view` reads the library and definitions; `reports.administer` drafts; `reports.approve` approves (a different person). Reading a definition never needs a source area verb (it holds no data); a KPI VALUE still follows RPT-05. API keys can read definitions with scope reports.view; they can never draft or approve (approve and administer are already outside `ServiceAccountService.MachineActions`, `Identity/ServiceAccounts.cs:43`; a test pins it).

**Audit and retention (D21, RS9).** Events `reporting.kpi.version_drafted`, `reporting.kpi.version_approved`, `reporting.kpi.version_superseded`; record type `kpi_definition_version` retained, no purge. No DELETE grant. The log is the change log required by the source text.

**Rule data defaults (orchestrator defaults, to confirm).** No literal threshold in compute code: RAG limits and exclusions come from rule data or the version parameters.

## SME lens notes

AI persona lenses, not experts; no certification claims. Tags: [V] read, [SME], [INF], [U].
- Raymond Guidry [SME]: no number without its definition one tap away; the library page and the card link are how he defends a figure [V persona file].
- Anil Raman [SME]: MTBF and MTTR exclusions must be visible and counted; a changed rule must show as a new version, not a changed trend [INF].
- Marcus Delacroix [SME]: PM compliance parameters (grace days, how cancelled and consolidated cycles count) stay where the planner already sets them [V grounding_A 2.1].
- Priya Nair [SME]: the approver differs from the drafter; with one administrator the product cannot change a definition (see open questions) [INF].
- All default formulas, the `reports.administer` draft right and the reject path are orchestrator defaults and RS rulings, to confirm [U].

## Acceptance

### RPT-08-AC1: Seeded library and definition text
- **Given** a tenant upgraded to Run 6
- **When** a user with reports.view opens scr-kpi-library and a KPI's Definition link
- **Then** every D7 KPI lists version 1, Approved, effective at seeding, the formula text built from its parameters, inclusion rules, time basis and the source note, rows without compute code say "Definition only, not yet computed", and no value is shown as 0

### RPT-08-AC2: Draft a new version
- **Given** the overdue KPI at version 1 (grace 0 days) and an administrator
- **When** they draft version 2 with grace 2 days and an effective date 14 days ahead
- **Then** the version is Draft, `reporting.kpi.version_drafted` is audited with old and new parameters, the formula preview reads the grace of 2 days (same builder as the compute), version 1 stays in force, and a past effective date is refused with 422 `effective_from_past`

### RPT-08-AC3: Different person approves
- **Given** the Draft of AC2
- **When** the same administrator tries to approve, then a different administrator approves
- **Then** the first attempt is refused with 403 (also when acting through a delegation), the second makes version 2 Approved with `reporting.kpi.version_approved`, and on the effective date version 1 becomes Superseded with `reporting.kpi.version_superseded`

### RPT-08-AC4: History is never restated
- **Given** results stored for periods ending before the version-2 date
- **When** version 2 takes effect and the same periods are viewed
- **Then** those periods still show version 1 and their stored values, periods ending on or after the date show version 2, and a roll-up across two sites on different versions is labelled "mixed rules"

### RPT-08-AC5: Immutable and append-only (negative)
- **Given** an Approved version
- **When** ww_app issues an UPDATE of its parameters, formula text or effective date, or a DELETE
- **Then** the UPDATE raises the guard error, the DELETE is refused (no grant), and only status transitions in the state table succeed

### RPT-08-AC6: Imported and excluded records
- **Given** 40 closed work orders of which 5 are imported and 2 carry `kpi_excluded`
- **When** the backlog or overdue card is read with `include_imported` false, then version 3 sets it true and takes effect
- **Then** the first shows "7 records excluded (imported 5, excluded flag 2)", the second counts the 5 imported and still excludes the 2 flagged, and the card states the setting

### RPT-08-AC7: Permission and API (negative)
- **Given** a user with reports.view only, a user with reports.create, and an API key with scope reports.view
- **When** each tries to draft or approve a version
- **Then** each gets 403 with a stable code, the key can read definitions and cannot draft, and nothing is stored

### RPT-08-AC8: Tenant and cross-org isolation
- **Given** organization A and B each with edited versions
- **When** a user of B requests a definition or version id of A, and the isolation suite runs for both tables
- **Then** 404 with the missing-record body, no row is visible, and the `NC1_` and `NC2_` negative controls fail as designed when RLS is removed from a copy

### RPT-08-AC9: PM compliance has one truth (regression)
- **Given** a saved PM compliance definition (grace 1 day regulated, 0 otherwise) in `pm_kpi_definition`
- **When** the library row for pm_compliance and the existing PM compliance page are read
- **Then** both show the same `FormulaText` and the same version, no second parameter set exists, and the Run 4 PM KPI save route and its audit are unchanged

### RPT-08-AC10: Empty and no-approver case
- **Given** an organization with a single administrator and a Draft
- **When** that administrator tries to approve
- **Then** it is refused, the screen says another person with the approve right is needed (text, not hidden), and version 1 stays in force

## Out of scope here

The compute code of the KPI sets (RPT-09 to RPT-12, RPT-27 in R2); targets (RPT-14); snapshots (RPT-07); settings screens (RPT-13); benchmark values (DG2: none).

## Open questions

- Single-administrator tenants cannot approve a definition change (RS2, no small-site exception chosen: conservative). Owner may rule an exception.
- Spec-accuracy note: D4 lists statuses Draft, Approved, Superseded only and calls the table append-only; a status change needs a guarded UPDATE of the status columns (as the receipt-line trigger does) and a rejected draft is recorded as Superseded with a reason. Flagged, not silently decided.

## Test notes

unit: formula text builder equals the compute parameters for every KPI code, version-in-force lookup (period end in the site zone). structural: no literal threshold in KPI compute (`RuleGoverned` family), event names registered (three segments), tables in Isolation classes, no DELETE grant, approve and administer never offered to keys. integration: every AC; baseline upgrade copies version 1 once (idempotent). frontend: scr-kpi-library and scr-kpi-version with stable `data-ww-form` names, "as of" label present, 320 px layout.
