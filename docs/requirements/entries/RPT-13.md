---
id: RPT-13
title: "Overdue rule and schedule-compliance basis are settings (drafted, approved by a different person, effective-dated)"
module: "Reporting and KPIs (RPT) - KPI settings"
priority: Must
phase: run6
slice: S5
status: Closed
resolved: 2026-11-09
resolution: "Run 6 R1 (1bb6b03, 113cd34) and R2 (2d5e314, R2b commit): the R1-scope ACs plus the carried R2 ACs (RPT-08 AC4 mixed rules, AC6 excluded counts; RPT-13 AC4-7 settings drive the KPIs) green. Disposition: resolved, integration and E2E verified."
progress: "Run 6 R1 built (commits 1bb6b03 and the R1b commit): R1 scope green; the acceptance items that depend on later rounds (dashboards, R2 calculators, exports) stay open and are listed in dev_status.md R1 section."
source: "Business_Requirements/cmms-business-requirements-G-reporting-and-kpis.md RPT-13 (G:28), cmms-phase-assignment.md:249; Runs/Run6/work/grounding_B.md RPT-13, RPT-09; grounding_A.md sections 2.1, 3.1, 3.3; Addendum Run 6 D4, D7, D8, D21; scope.md line 40 (lean 5)"
parent: "RPT-13 (Module G). Round R1. Built on RPT-08 (a setting is a parameter of a KPI definition version)."
decisions: ["Addendum D4", "Addendum D7", "Addendum D8", "Addendum D21", "RS2", "RS12"]
owner-overlap: "RPT-08 (versions and approval), RPT-09 (overdue and schedule compliance KPIs), RPT-10 and RPT-11 (downtime rate), RPT-12 (slow-mover days), RPT-14 (targets are separate), AST-29 (downtime cost rate table), PMS-11 (PM compliance parameters stay in pm_kpi_definition)"
screens: ["scr-kpi-settings"]
components: ["KpiSettingsService", "kpi_definition_version.parameters (typed)", "scr-kpi-settings", "KpiVersionResolver (RPT-08)"]
---

# RPT-13 - Overdue rule and schedule-compliance basis are settings

## Requirement

Source text (Module G, Must): the overdue rule and the schedule-compliance basis are settings; the setting in force shows beside the KPI; a change to the overdue rule or grace window creates a new KPI definition version (RPT-08) and earlier results stay snapshotted under the version in force; roll-ups across sites with different settings are labelled "mixed". Valid values are not enumerated in the requirement; the defaults below are orchestrator defaults, to confirm with a practitioner (RS12).

**Settings (Addendum D7, D8), each stored as a typed parameter of a KPI definition version, never a free-standing flag:**

| Setting | KPI definition that owns it | Values | Default | Notes |
|---|---|---|---|---|
| Overdue grace days | `overdue` | whole days 0 to 60 (bounds from rule data, not literals) | 0 | an open order is overdue when its due date is earlier than TODAY IN THE SITE TIME ZONE minus the grace days |
| Overdue counts statuses | `overdue` | a subset of the open statuses (approved, planned, scheduled, in_progress, on_hold) | all open statuses | closed, completed and cancelled orders are never overdue |
| Schedule-compliance basis | `schedule_compliance` | `count` or `hours` | `count` | count: PM cycles completed on or before due (per `pm_cycle.outcome`) over cycles due; hours: the same ratio weighted by the work orders' estimated hours; cycles without estimated hours are excluded from the hours basis and counted |
| Downtime cost rate source | `downtime_cost` | `asset_rate` (use the customer's effective-dated rate) | `asset_rate` | see Spec-accuracy note: the rate itself stays in `app.downtime_cost_rate` |
| Slow-mover days | `slow_movers` | whole days 30 to 730 (rule data bounds) | 180 | consumed by RPT-12; INV-21 (stale-part threshold) is Could/Later so this is the only place it is set |

Not settings here: targets and alert thresholds (RPT-14, RPT-04), PM compliance grace days and how cancelled, skipped, suspended and consolidated cycles count (they stay in `app.pm_kpi_definition`, PMS-11, edited where the planner already edits them, grounded in `Scheduling/PmGeneratorReads.cs:132-190`).

**Change control (Addendum D8, RS2).** A change to the overdue rule, the compliance basis or the downtime rate source is DRAFTED by one administrator (`reports.administer`) and APPROVED by a different person (`reports.approve`, `IApprovalPolicy.EnsureSeparateApprover`, fixed, also through a delegation), takes effect from a FUTURE date (never in the past), and is audited with the old and the new value. Mechanically it is a new Draft version of the owning KPI (the RPT-08 state table: Draft, Approved, Superseded); scr-kpi-settings is a friendly front for that flow (one form per setting, shows the version in force, the pending draft and who must approve). Slow-mover days follows the same path. Tenant scope only: there is NO per-site override (conservative; a site that switches rules does so on an effective date for the whole tenant, and history keeps the old version). Edge cases the screen and the cards handle: a month with no completed work orders shows "No data in this period" (never 100 percent or 0), a KPI with no target shows trend only (RPT-14), a roll-up over versions or time zones is labelled "mixed rules" and lists the versions.

**What the rule changes and what it does not.** The `overdue` KPI and every report that says "overdue by the KPI rule" use the setting. The operational overdue behaviours already built in Run 3 (the daily overdue notice job `Wrenchwell.Modules.Work/WorkOrderOverdue.cs`, the project progress count `ProjectService.OverdueAsync` at `ProjectService.cs:605`) keep their own rule (due date earlier than the site date, no grace). A card therefore states "Overdue (reporting rule: due date plus 2 grace days)". Aligning the notice job to the setting is NOT done here (stricter, no silent change to a notification); it is listed in the open questions.

**Where the figure shows the setting.** Every card and report that depends on a setting prints it in the definition line ("Overdue = due date earlier than today at the site by more than 2 days; version 3, effective 2026-12-01"), from the formula text builder (RPT-08), never from separate text.

**REUSE (confirmed paths):** the RPT-08 tables and approval flow, `IApprovalPolicy.EnsureSeparateApprover`, `SiteDateMath` and `BusinessDate` (`Wrenchwell.Data/BusinessDate.cs`) for the site date, `app.downtime_cost_rate` (AST-29, "Changes insert a new effective row", `docs/data-dictionary/app.md`), `pm_cycle` (`outcome`, `late_days`, `due_local_date`), `work_order.due_date`, `work_order.estimated_hours`, `.ww-kpi` tile CSS. **NET-NEW (not found by "overdue rule", "compliance basis" in settings code):** the typed parameter schemas, `KpiSettingsService`, scr-kpi-settings (one lazy route under `reports`).

**Permissions (D2, RS).** View: `reports.view`. Draft: `reports.administer`. Approve: `reports.approve`, different person. API keys read the setting in force through the definition endpoint; they cannot draft or approve.

**Audit and retention (D21).** `reporting.kpi.version_drafted`, `reporting.kpi.version_approved`, `reporting.kpi.version_superseded` with old and new parameters; retained (record type `kpi_definition_version`).

## SME lens notes

AI persona lenses, not experts; no certification claims. Tags: [V] read, [SME], [INF], [U].
- Marcus Delacroix [SME]: the grace window and the count or hours basis are exactly the choices that change a planner's compliance number; they must show beside the figure [V grounding_B RPT-13].
- Raymond Guidry [SME]: edge cases he tests first: a site that switched overdue rules, a month with no closed work orders, multi-site roll-ups across time zones [V persona file line 37 via grounding_B].
- Walter Fontaine [SME]: a setting that moves a compliance figure is a controlled change with two people and a trace [INF].
- Priya Nair [SME]: a tenant-wide setting with effective dates is simpler to defend than per-site switches [INF].
- Valid values, bounds, defaults and the no per-site decision are orchestrator defaults to confirm (RS12) [U].

## Acceptance

### RPT-13-AC1: Settings screen shows the version in force
- **Given** an administrator opens scr-kpi-settings in a fresh Run 6 tenant
- **When** the page loads
- **Then** it lists overdue grace days 0, statuses all open, compliance basis count, downtime rate source asset_rate and slow-mover days 180, each with version 1, its effective date, the formula text and the as-of label, and no pending drafts

### RPT-13-AC2: Draft, approve by a different person, effective date
- **Given** the overdue grace setting at 0 days
- **When** administrator A drafts 2 days effective 2026-12-01 and administrator B approves
- **Then** `reporting.kpi.version_drafted` and `reporting.kpi.version_approved` are audited with old and new value, version 1 applies to periods ending before 2026-12-01 and version 2 afterwards, and the card states the grace in force

### RPT-13-AC3: Same person, past date and bounds (negative)
- **Given** the same draft
- **When** A tries to approve their own draft, a draft is saved with an effective date of yesterday, and another with grace 61
- **Then** the approval is refused with 403, the past date is refused with 422 `effective_from_past`, grace 61 is refused with 422 naming the rule-data bound of 60, and nothing is stored on refusal

### RPT-13-AC4: Overdue in the site time zone with grace
- **Given** an order due 2026-12-10 at a site in America/Chicago and another at a site in Pacific/Auckland, grace 2 days, and a clock instant of 2026-12-13 03:00 UTC
- **When** the overdue KPI is computed
- **Then** the due date is compared with each site's own local date minus 2 days (Chicago local date 2026-12-12, limit 2026-12-10, due date not earlier: not overdue; Auckland local date 2026-12-13, limit 2026-12-11, due date earlier: overdue), and a completed or cancelled order is never counted

### RPT-13-AC5: History keeps its rule, roll-up says mixed
- **Given** a month before and a month after the version change and a two-site roll-up where Site A switched on the date and Site B is on the old version because of an effective date inside the period
- **When** the monthly trend and the roll-up are read
- **Then** each month shows its own version and value, the roll-up is labelled "mixed rules" with the version list, and no stored value changes

### RPT-13-AC6: Hours basis excludes unknown hours and counts them
- **Given** the compliance basis set to hours and 10 cycles due of which 2 have no estimated hours
- **When** schedule compliance is computed
- **Then** the 8 cycles with hours form the ratio, the card says "2 cycles excluded (no estimated hours)", and no excluded cycle is counted as on time or late

### RPT-13-AC7: Empty period
- **Given** a site with no work orders due in the month
- **When** overdue and schedule compliance are read
- **Then** the card says "No data in this period" with the as-of label, not 0 and not 100 percent

### RPT-13-AC8: Regression, the Run 3 overdue notice and the PM KPI are unchanged
- **Given** grace set to 2 days in the reporting rule
- **When** the daily overdue notice job runs and the PM compliance definition page is read
- **Then** the notice job still announces orders due before the site date (no grace), the project progress overdue count is unchanged, and `pm_kpi_definition` and its save route behave as in Run 4

### RPT-13-AC9: Permission and tenant (negative)
- **Given** a user with reports.view only, an API key, and a user of organization B
- **When** each tries to draft a setting, and B requests a setting version id of A
- **Then** the first two get 403, B gets 404 with the missing-record body, and nothing is stored

## Out of scope here

KPI values and snapshots (RPT-07, R2 KPI sets); per-site overrides; changing the operational overdue notice rule; the downtime rate table itself (AST-29, Assets).

## Open questions

- Spec-accuracy note on D8: the Addendum lists "downtime rate" as a setting changed by draft and approval. The rate already lives in `app.downtime_cost_rate` (customer-entered, effective-dated, edited in Assets). This entry keeps the rate there and makes only the KPI's choice of rate source a versioned setting; if Owner wants the rate itself approved by a second person, that changes the Assets area and is a separate ruling.
- Should the daily overdue notice adopt the grace setting? Lean no (a notification must not change silently); confirm.
- The hours basis uses estimated hours; if no estimated hours are filled in practice the basis is unusable until they are (listed for a practitioner).

## Test notes

unit: overdue date arithmetic per site zone and grace, hours-basis weighting, version-in-force lookup at period end. integration: every AC; approval route and refusal; effective-date switch. structural: parameter bounds come from rule data (no literal 60 or 730 in code), event names registered. frontend: scr-kpi-settings with stable `data-ww-form` names, pending-draft banner, 320 px layout, "as of" label.
