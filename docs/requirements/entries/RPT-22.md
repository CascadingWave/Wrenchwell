---
id: RPT-22
title: "Custom dashboards"
module: "Reporting and KPIs (G) - Dashboards"
priority: Must
phase: run6
slice: S5
status: Closed
resolved: 2026-11-09
resolution: "Run 6 R3, commits ee20b36 (backend) and the R3b commit (K311-K322): built and verified red then green (unit, structural, R3 integration, vitest, E2E run6-r3 4/4 with 0 failed requests per page; affected chains run6-r1, run6-r2 and Run 5 green). Partial items as written in the change set section 6 and the register (no PDF: print view and CSV; report exports above the queue threshold answer 422 export_queue_required). Disposition: resolved, integration and E2E verified."
source: "Business_Requirements/cmms-business-requirements-G-reporting-and-kpis.md:47 (RPT-22); cmms-phase-assignment.md:258; Runs/Run6/work/grounding_B.md section 3 RPT-22"
parent: "RPT-22 (Module G). Round R3."
decisions: ["Addendum D11", "Addendum D3", "Addendum D2", "Addendum D21", "Addendum D22", "RS1", "RS9"]
owner-overlap: "RPT-19 (shared dashboard component and tables), RPT-02 (saved reports as tiles), RPT-05 (access), RPT-06 (no tier gating, unlimited), RPT-03 (schedule a dashboard, R4)"
screens: ["scr-rpt-dash-list", "scr-rpt-dash-edit", "scr-rpt-saved"]
components: ["dashboard and dashboard_tile (M070)", "DashboardService", "share audience filter", "tile picker"]
---

# RPT-22 - Custom dashboards

## Requirement

Source text (G:47): unlimited custom dashboards per user, shareable by role or site. Depends on RPT-02 (saved reports as tiles), RPT-05, RPT-19 (shared component). The row gives no numbers.

**Model (D11).** A custom dashboard is a `dashboard` row of kind `custom` (owner, name 1 to 80 characters unique per owner ignoring case, layout jsonb, audience, `retired_at`) with `dashboard_tile` rows of kind `kpi` | `report` | `list` (ref to a KPI definition code, a catalog report code or a saved report id, or a live list id). Same tables and component as RPT-19 (no second implementation). Unlimited dashboards per person (RPT-06, no count cap, no tier gating); the number of tiles per dashboard is capped by rule data (`reporting.dashboard max_tiles`, default 12, to confirm), which is a layout rule, not a quota on dashboards.

**Create and edit.** `reports.create` creates, edits and retires the person's own dashboards; `reports.view` alone opens dashboards shared with the person. The tile picker lists only sources the editor may see (a source the editor cannot read is never offered or stored by that editor). Retire, never delete: `retired_at`; the DeleteGuard `Governed` table gains `dashboards` (as RPT-19). Events: `reporting.dashboard.saved` (create, edit, share change: payload carries the audience change as old and new), `reporting.dashboard.retired`. D21 has no `reporting.dashboard.shared` name; a share change is a `saved` event with the audience in the payload (spec-accuracy note: one event name fewer than `reporting.report.shared`, kept to avoid widening D21).

**Sharing never widens data (D11, RS1).** Audience = none (private), one or more roles, and optionally one or more sites as a NARROWING filter (G:47 says role or site; D11 names roles; a site list only limits who in the audience is shown the dashboard, it grants no data). Sharing is allowed to a role only by an owner who holds `reports.create`; sharing needs no extra verb but is audited. Every tile is evaluated with the VIEWER's access: source verb, site scope and cost rule (D3), never the sharer's. A tile the viewer cannot read is replaced by the notice "You do not have access to this tile's data" (no title of the hidden report, no count, no hint of values); a tile the viewer may read shows only the viewer's rows. A dashboard with no readable tile shows the notice for each and an explanation, not an empty page. A shared saved-report tile whose report was retired shows "This report was retired". The owner keeps seeing the dashboard as it is for the owner; a "view as my role" preview in the editor shows the omissions without changing data.

**Roles that cannot see a dashboard.** A role with no `reports.view` never lists or opens one (404 on the id, same as a missing record). A Requester or an Operator and Driver cannot be a recipient: the share dialog offers only roles that hold `reports.view`.

**List and open.** scr-rpt-dash-list: mine, shared with me, retired (owner only); each row shows owner, audience summary and last edited date. Opening is lazy under the ONE `reports` parent route; phone layout 320 px single column. Tiles show as-of labels (RPT-07) and definition links (RPT-08) like RPT-19. A personal copy of a role default (RPT-19) appears in this list.

**Delivery and export.** A dashboard can be printed (the browser print view with the as-of label and the viewer's own data; PDF is PARTIAL by ruling). Scheduling a dashboard is RPT-03 (R4). A tile's report can be exported through RPT-23 by a person with `reports.export` and the source verb.

REUSE (confirmed): the saved filter naming rule shape (`PersonPreferences.cs:56,238-253`), `.ww-kpi` and `.ww-asof` styles (`ww.css:113-115,312`). NET-NEW: sharing audience model, scr-rpt-dash-list, share dialog. Not found by shared view, favourite report, pinned in the frontend or backend (grounding_A 2.3): no org-level sharing exists to reuse.

## SME lens notes

AI persona lenses, not experts. Tags: [V] read, [SME], [INF], [U].

- Marcus Delacroix [SME]: planners build "my weekly meeting page" and share it with the team; it must show each reader only what the reader may see [V G:47].
- Priya Nair [SME]: sharing is the classic leak path; evaluating at the viewer is the control, and the negative test is the contract [V grounding_B RPT-22 gap].
- Raymond Guidry [SME]: a shared page that hides a tile must say it hides one, not show a smaller page that looks complete [INF].
- Walter Fontaine [SME]: an audit-facing dashboard shared with an auditor role shows audit data only if the auditor holds the audit verb [INF].
- The tile cap and sharing granularity are orchestrator defaults, to confirm.

## Acceptance

### RPT-22-AC1: Create, share and read a custom dashboard

- **Given** a Planner with reports.create and 3 saved reports, and a Supervisor role that holds reports.view
- **When** the Planner builds "Weekly review" with 4 tiles and shares it with the Supervisor role
- **Then** the Supervisor sees it under "Shared with me", the audit shows `reporting.dashboard.saved` with the audience change (old none, new Supervisor), and the Planner can retire it later

### RPT-22-AC2: Viewer's access, never the sharer's (negative)

- **Given** an Administrator with all sites and view_costs shares a dashboard containing a cost KPI tile and a Site B work-order list with the Supervisor role, and a Supervisor limited to Site A without view_costs
- **When** the Supervisor opens it
- **Then** the cost tile is replaced by a notice with no value, the list shows Site A rows only, a direct request for Site B rows answers 404, and nothing from the Administrator's view is returned

### RPT-22-AC3: Hidden tile is stated, not silent

- **Given** a dashboard of 4 tiles of which 2 are unreadable by the viewer
- **When** the viewer opens it
- **Then** two tiles render, two show "You do not have access to this tile's data" with no hidden title, and an all-unreadable dashboard shows the explanation instead of an empty page

### RPT-22-AC4: Unlimited dashboards, capped tiles

- **Given** a person who has created 60 custom dashboards and `max_tiles` 12
- **When** the person creates the 61st dashboard, and adds a 13th tile to one
- **Then** the 61st is created (no per-person count cap, no tier or pack gate), the 13th tile is refused 422 `too_many_tiles`, and the limit comes from rule data

### RPT-22-AC5: Audience must be able to see dashboards (negative)

- **Given** the share dialog for a Technician with only reports.view, and a Requester with no reports grant
- **When** the owner opens the role list and tries to post the Requester role by API
- **Then** the Requester role is not offered, the API answers 422 `audience_not_allowed`, and a Requester asking for the dashboard id gets 404

### RPT-22-AC6: Retire and retired source

- **Given** a shared dashboard with a tile on a saved report that is then retired
- **When** the owner retires the dashboard, and separately when the saved report is retired first
- **Then** retirement sets `retired_at` with `reporting.dashboard.retired` audited and hides it from "Shared with me", the tile on the retired report reads "This report was retired", and DELETE answers 405 with the record-specific refusal

### RPT-22-AC7: Site audience narrows only

- **Given** a dashboard shared with the Planner role and the site list set to Site A, and a Planner assigned to Site B only
- **When** each Planner opens the list of shared dashboards
- **Then** the Site B Planner does not see it, a Site A Planner sees it with only Site A data, and widening the site list does not give any viewer more data

### RPT-22-AC8: Isolation and permission (negative)

- **Given** a user of organization B and a user holding reports.view but not reports.create
- **When** B requests an organization A dashboard id, and the second user posts a new dashboard
- **Then** B gets 404, the second user gets 403, nothing is stored, and the isolation test for dashboard and dashboard_tile has NC1_ and NC2_ with a failing negative control

### RPT-22-AC9: Sibling and regression

- **Given** the RPT-19 role default and a personal copy of it
- **When** the copy is edited and the role default is later changed by an Administrator
- **Then** the copy is unchanged, appears in "Mine", and the role default keeps working with the same tables and component

## Out of scope here

Scheduled delivery of a dashboard (RPT-03, R4), public or external sharing links (no external access), embedding in other pages, a chart library.

## Open questions

- Whether sharing by individual person is needed (lean: no; role and site cover G:47; a person is reachable through a single-person role if an administrator wants it).
- Tile cap 12 (lean: keep).

## Test notes

unit: audience evaluation (role plus site narrowing), tile resolver. structural: `dashboards` in the DeleteGuard allow-list, no DELETE grant, record types retire-only. integration: every AC above, viewer-evaluation matrix with a failing negative control (a build that evaluates at the sharer must fail), isolation class. frontend unit: share dialog roles list, hidden-tile notice. e2e: share between two users and check the different views.
