---
id: RPT-19
title: "Role dashboards, editable"
module: "Reporting and KPIs (G) - Dashboards"
priority: Must
phase: run6
slice: S5
status: Closed
resolved: 2026-11-09
resolution: "Run 6 R3, commits ee20b36 (backend) and the R3b commit (K311-K322): built and verified red then green (unit, structural, R3 integration, vitest, E2E run6-r3 4/4 with 0 failed requests per page; affected chains run6-r1, run6-r2 and Run 5 green). Partial items as written in the change set section 6 and the register (no PDF: print view and CSV; report exports above the queue threshold answer 422 export_queue_required). Disposition: resolved, integration and E2E verified."
source: "Business_Requirements/cmms-business-requirements-G-reporting-and-kpis.md:44 (RPT-19); cmms-phase-assignment.md:255; Runs/Run6/work/grounding_B.md section 3 RPT-19; DR:90 (DG5 resolved)"
parent: "RPT-19 (Module G). Round R3."
decisions: ["Addendum D11", "Addendum D28", "Addendum D2", "Addendum D3", "Addendum D5", "Addendum D21", "Addendum D22", "Addendum D23", "RS1", "RS9"]
owner-overlap: "RPT-20 (operations leader page, a fixed dashboard), RPT-22 (custom dashboards share the component), RPT-09 to RPT-12 (tile sources), RPT-05 (access), RPT-07 (as-of), RPT-14 (targets on tiles)"
screens: ["scr-rpt-home", "scr-rpt-dash-edit", "scr-rpt-dash-list"]
components: ["dashboard (M070)", "dashboard_tile (M070)", "DashboardService", "role default seed (TenantProvisioning and baseline upgrade)", "SVG sparkline and bar components", "Home route switch"]
---

# RPT-19 - Role dashboards, editable

## Requirement

Source text (G:44): role dashboards for maintenance manager, planner, technician (my day, my work, my qualifications), storeroom, safety and compliance, multi-site rollup and operations leader. Each role has a shipped default page (Must). A tile whose source data is not set up shows "not set up", not blank or zero. Defaults are editable. DG5 is resolved (DR:90). The BR gives no tile list for the roles other than the operations leader; the defaults below are orchestrator defaults, to confirm (RS12).

**Model (D11).** `dashboard` (owner, name, kind `role` | `custom`, role reference for kind role, layout jsonb, `retired_at`, row version) and `dashboard_tile` (kind `kpi` | `report` | `list`, ref, position, size). One default dashboard per baseline role is SEEDED: by `TenantProvisioning` for new tenants and by the baseline upgrade (`Hosting/TenantBaselineUpgrades.cs`) for existing ones, from definitions held in code so "restore shipped default" is possible. An administrator edits the role default (`reports.administer`); a person with `reports.create` may make a personal copy (kind custom, owner the person). Technician and Storeroom hold `reports.view` only (D2, "own dashboard only"): they see their role default and cannot copy or edit (RS, conservative reading; see the spec-accuracy note). No DELETE route: `retired_at` (the DeleteGuard `Governed` table in `backend/src/Wrenchwell.Api/Infrastructure/DeleteGuard.cs` gains `dashboards`).

**Shipped defaults (4 to 6 tiles each; Raymond's rule: no 30-tile pages).** Tile source is a KPI (RPT-09 to RPT-12 names from D7), a catalog list/report (RPT-01) or a live list. A maximum of 12 tiles per dashboard is rule data (`reporting.dashboard max_tiles`, default 12, to confirm).

| Baseline role (Tenancy.Contracts/TenancyContracts.cs:126-136) | G:44 role | Default tiles |
|---|---|---|
| Administrator | maintenance manager plus admin | backlog, overdue, PM compliance, data-quality open items (DQ-01), pending approvals list, availability |
| Supervisor/Approver | maintenance manager | backlog, overdue, PM compliance, pending approvals list, availability, maintenance cost this month (needs view_costs) |
| Planner/Scheduler | planner | ready backlog, schedule compliance, planned versus reactive, PM due in 14 days (PM-02), overdue |
| Technician | technician: my day, my work, my qualifications | my open work orders (live list), overdue assigned to me, my qualifications expiring (qualifications.view), PM due on my assets this week |
| Storeroom | storeroom | parts below reorder point (INV-03), held receipt lines, stockout count, open purchase orders expected this week (PUR-01), stock value (needs view_costs) |
| Read-only/Auditor | safety and compliance | overdue regulated inspections (CMP-02), calibration overdue (CMP-01), clock breaches (CMP-03), PM compliance, open data-quality items, certificates expiring ("not set up" until RPT-15 supplies it) |
| Requester; Operator and Driver | - | none: no `reports` grant (D2), Home stays the card page |

Multi-site rollup is a SCOPE, not a role: every default has a site selector (my sites / one site); a rollup across sites with different overdue or compliance rules is labelled "mixed rules" (RPT-09). The operations leader page is RPT-20.

**Tile states.** Each KPI tile shows value, unit, definition link (RPT-08), the target and RAG status when a target exists (RPT-14; "no target set" otherwise), a sparkline from snapshots, and "As of <time>" for snapshot-based figures (RPT-07, D5); live lists carry no as-of. Reconciliation of D3 and D11, applied here: on a ROLE dashboard a tile whose source verb the viewer lacks entirely is omitted (the layout closes up); a KPI tile that needs only the cost verb shows "Not available for your role"; a source not set up shows "Not set up"; a SHARED tile that the viewer cannot read is replaced by a notice (D11). No tile ever shows zero for unavailable data.

**Home (D28).** When the person holds `reports.view` the Home route renders the person's role dashboard (precedence for a person with several roles: Administrator, Supervisor/Approver, Planner/Scheduler, Read-only/Auditor, Storeroom, Technician, or the person's saved choice in preference `home.dashboard`; a custom role falls back to the Technician-style "my work" default [INF]); the existing card page stays reachable as "Home (links)". The existing accessible names and titles that demo selectors depend on are kept. The dashboard component loads lazily from the Home route under the ONE `reports` parent so the initial bundle (599.96 of 600 kB) does not grow. Phone layout (320 px): one column, tiles stack, no horizontal scroll.

**Edit (scr-rpt-dash-edit).** Tile picker lists only tiles whose source the editor may see; reorder, resize (1 or 2 columns), remove; "restore shipped default"; a personal copy starts from the role default. Edits are audited: `reporting.dashboard.saved` (old and new layout hash, role, reason for a restore), `reporting.dashboard.retired`. Sharing of custom dashboards is RPT-22.

Permissions: view `reports.view`; edit role default `reports.administer`; personal copy `reports.create`; every tile's data follows the viewer's source verb, site scope and cost rule (D3). Tenant isolation: new tables composite PK, FORCE RLS, no DELETE grant, row-version trigger, record type (retained, retire only, D21), isolation class with NC1_ and NC2_.

REUSE (confirmed): `.ww-kpi`, `.ww-kpi-val`, `.ww-kpi-def` tile CSS (`frontend/src/styles/ww.css:113-115`), `.ww-asof` (`ww.css:312`); HomePage (`frontend/src/app/features/admin/users.ts:582-585`, a card grid of Users, Roles, Account: no dashboard exists, grounding_A 1.3); baseline role definitions and upgrade (`TenantProvisioning.cs`, `TenantBaselineUpgrades.cs`). NET-NEW: dashboard tables (M070), seed definitions, SVG sparkline and bar, scr-rpt-home, scr-rpt-dash-edit, scr-rpt-dash-list.

## SME lens notes

AI persona lenses, not experts. Tags: [V] read, [SME], [INF], [U].

- Raymond Guidry [SME]: few tiles, each one a decision; a number with no definition one tap away is refused [V persona file].
- Rosalie Thibodeaux [SME]: the technician page is "what do I do next" on a phone; assigned work first, no cost, no charts [INF].
- Gwendolyn Hebert [SME]: the storeroom page answers "what must I order or receive today" [INF].
- Walter Fontaine [SME]: the compliance page shows overdue and expiring first and says "not set up" where a record type is not built [V grounding_B RPT-15].
- Marcus Delacroix [SME]: planners want ready backlog and schedule compliance beside each other [INF].
- Tile lists per role are orchestrator defaults, to confirm with each persona (RS12).

## Acceptance

### RPT-19-AC1: Each baseline role gets its shipped default

- **Given** a new tenant and an existing tenant upgraded by the baseline job
- **When** the seed runs
- **Then** six role dashboards exist (Administrator, Supervisor/Approver, Planner/Scheduler, Technician, Storeroom, Read-only/Auditor) with 4 to 6 tiles each as tabled, none for Requester or Operator and Driver, a second run adds nothing, and `reporting.dashboard.saved` is audited with the system actor

### RPT-19-AC2: Home becomes the role dashboard

- **Given** a Supervisor with reports.view and a Requester without it
- **When** each opens Home
- **Then** the Supervisor sees the Supervisor dashboard with a "Home (links)" entry to the card page, the Requester sees the existing card page unchanged, and the existing accessible names of the card page are unchanged

### RPT-19-AC3: Tiles follow the viewer's access

- **Given** the Supervisor default with the cost tile, a Supervisor with work_orders.view_costs at Site A only, and a Supervisor without it
- **When** each opens the page with the site selector on "my sites"
- **Then** the first sees cost for Site A only, the second sees "Not available for your role" in the cost tile (not 0), and a Storeroom viewer of a shared tile whose source they cannot read sees the notice

### RPT-19-AC4: Not set up, empty and as-of

- **Given** the Auditor default in a tenant without a certificates record, and a site with no closed orders this month
- **When** the page is opened
- **Then** the certificates tile reads "Not set up" (not blank or zero), a ratio KPI with no denominator reads "No data this period" and not 0 percent, snapshot-based tiles show "As of <time>", and live-list tiles show none

### RPT-19-AC5: Administrator edits the role default; copy is personal

- **Given** an Administrator with reports.administer, a Planner with reports.create, and a Technician with view only
- **When** the Administrator removes a tile from the Planner default, the Planner makes a personal copy and adds a tile, and the Technician tries to edit
- **Then** the Planner role default changes for every Planner, `reporting.dashboard.saved` records old and new layout, the Planner copy affects only that person, the Technician is refused 403 and sees no edit control, and "restore shipped default" returns the code-held layout and is audited

### RPT-19-AC6: Tile limit and picker honour access

- **Given** `max_tiles` 12 and a dashboard with 12 tiles, and a Storeroom editor picking a tile from a dataset they may not see
- **When** a 13th tile is added and the picker is opened
- **Then** the 13th is refused 422 `too_many_tiles`, the picker does not list the unreadable source, and the limit value comes from rule data

### RPT-19-AC7: Retire, no delete (negative)

- **Given** a personal copy
- **When** the owner retires it and a DELETE is sent to `/dashboards/{id}`
- **Then** `retired_at` is set with `reporting.dashboard.retired` audited, Home falls back to the role default, and DELETE answers 405 with the record-specific refusal

### RPT-19-AC8: Isolation, site and no tier gating (negative)

- **Given** a user of organization B, a tenant without any pack, and a Site B tile read by a Site A user
- **When** each requests an organization A dashboard id, opens the default, and requests the Site B figure
- **Then** B gets 404, the default shows in full on a tenant with no pack or plan flag, the Site A user gets no Site B figures, and the isolation tests for both tables carry a failing negative control

### RPT-19-AC9: Phone layout and sibling

- **Given** the Technician default at 320 px and the existing card page
- **When** the page is opened and a tile is tapped
- **Then** tiles stack in one column without horizontal scroll, a tile opens its list or definition, and the card page, menu and Users, Roles, Account links work as before

## Out of scope here

Custom dashboard sharing (RPT-22), the operations leader page (RPT-20), scheduled delivery of a dashboard (RPT-03, R4), a chart library, accessibility work (rescinded).

## Open questions

- Tile lists per role (lean: ship the table above and revise after the first practitioner walk).
- Whether Technician and Storeroom may make a personal copy (lean: no, per D2 "own dashboard only"; Owner may widen).

## Test notes

unit: tile-state resolver (omit, not available, not set up, no data), precedence rule for Home. structural: dashboard and dashboard_tile registered with retire-only record types, no DELETE grant, `Governed` table contains dashboards, per-role seed definitions all reference existing tile sources. integration: every AC above, seed idempotence on upgrade, site and cost matrix, isolation class for both tables. frontend unit: tile states, Home switch. e2e (desktop and 320 px): sign in as Supervisor and Technician, open Home, edit a role default as Administrator.
