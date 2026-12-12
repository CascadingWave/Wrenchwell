---
id: PEN-38
title: "Mothballed status and idle-since"
module: "Pack enablement (PEN, Module K)"
priority: Should
phase: run9
slice: "K"
round: "R5"
status: Resolved
source: "K file row PEN-38; CG-31; F5 CG13, F1 G7; REF-34; SAF-60; grounding K5 PEN-38 (SAF-38a, 38b, 38c)"
tag: PARTIAL
decisions: ["Addendum D17", "D27", "D28", "AM-15 (K text)"]
owner-overlap: "AST-15 (asset statuses), AST-16 (retire), PEN-16 (retire anchor, R2), AM-15 (R2), reporting views and KPIs that enumerate statuses"
screens: ["Asset status dialog (existing, adds Mothballed)", "Idle assets list (existing list pattern)"]
components: []
---

# PEN-38 - Mothballed status and idle-since

## Requirement

Full source text: "**Mothballed status and idle-since.** Asset status adds **mothballed** (with interval and source; no downtime; distinct from standby and out of service). Standby gets a **since** date so idle time can be reported"

## Grounding

Tag: PARTIAL. REUSE: status events with `effective_at`, the standby status, the change-status service. NET-NEW: the mothballed value, an interval, the surfaced since date, an idle report.

Evidence (K5):
- `asset.status` CHECK in M008 generated:114 and `asset_status_event.from_status/to_status` CHECK (M008:163-164) list five values; no mothballed.
- `ChangeStatusAsync` accepts `AssetStatuses.Operating` (in service, out of service, standby), AssetService.Status.cs:31; downtime derivation opens an interval only on out of service (`DeriveDowntime` :323), so standby and mothballed are not downtime.
- Every status event has `effective_at`, so a standby since date is the latest event with `to_status = 'standby'`.
- Status enumerations to check: `M072_ReportingDeliveryPlatform.sql:869,902`, `DataQualityComplianceKpis.cs:86` (`"in_service"`).
- Retire code AssetService.Status.cs:59.

SAF findings for this row:
- SAF-38a: K says standby "gets a since date"; it already has one per event. Only a surfaced read (asset field and report) is missing, no schema change.
- SAF-38b: widening `asset.status` and both event CHECKs touches S1 tables (M008). It is an additive CHECK widening only (the M029 and M062 pattern). AM-15 also needs the refrigerant appliance retention anchor to be its own retire event (PEN-16, R2); retiring from mothballed must stay possible.
- SAF-38c: views and KPIs that list statuses must be checked so that mothballed assets are not counted as in service or as out of service.

## Design

New migration (number assigned at build), additive:
- Drop and re-add (NOT VALID then VALIDATE) the status CHECK on `app.asset` and the `from_status` and `to_status` CHECKs on `app.asset_status_event`, adding `mothballed`. Mirror the C# list in `AssetStatuses`; `AssetStatuses.Operating` gains the value; the prompt "Choose in service, out of service, standby or mothballed" is updated.
- `app.asset_status_event` gains `mothball_interval_days integer NULL` (CHECK > 0 and required when `to_status = 'mothballed'`, enforced by a CHECK that does not touch old rows). The expected review date is derived as `effective_at` local date plus the interval. The existing `source` column carries who or what decided it (its CHECK, if any, is read from the catalog at build and widened additively only if needed).
- Transitions: in_service, standby or out_of_service to mothballed (reason and interval required); mothballed to in_service or standby (no downtime; if the asset is returning from a failure the normal out of service rules apply instead) and mothballed to retired (retire anchor of PEN-16 unchanged). Mothballed to out of service is refused: an asset is not broken while parked (`asset_status_transition_not_allowed`).
- Downtime: mothballed and standby never open a downtime interval; unchanged code path, proved by test.
- Standby and mothballed since: `AssetService.Detail` returns `idle_since` (local date of the latest event into standby or mothballed) and `idle_days` computed against the site time zone (M046 history reused). `GET /assets/idle` lists standby and mothballed assets with since date and days, filterable by site and status (area Assets View). No new table.
- Views and KPIs: update the enumerations in M072 consumers and `DataQualityComplianceKpis.cs:86` so mothballed is excluded from in service counts and from compliance denominators only where the existing standby rule does the same; a structural test lists every status string in views and KPI code.
- Audit: the existing asset status change event keeps its name and carries to_status mothballed and the interval; no new event name. Retention unchanged (status events follow the asset).
- Endpoint: the existing status change route (area Assets, existing permission) accepts the new value; `GET /assets/idle` is new (`Areas.Assets, Actions.View`).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette Landry [SME]: an appliance parked for a season is not retired, and its refrigerant record must stay live until its own retire event [INF].
- Raymond Guidry [SME]: idle time is a number a leader asks for; it must come from one date, not from a spreadsheet [INF].

## Acceptance

### PEN-38-AC1: mothball an asset with an interval
- **Given** asset RTU-07 in service at the Lafayette Plant (America/Chicago)
- **When** a user sets mothballed effective 2026-12-01 with interval 90 days and reason "Seasonal shutdown"
- **Then** the status reads mothballed, the review date reads 2027-03-01, the status event stores the interval, and the downtime report for December 2026 shows 0 hours for RTU-07

### PEN-38-AC2: interval is required and out of service is refused (negative)
- **Given** RTU-07 in service, then mothballed
- **When** a user sets mothballed with no interval, and then sets out of service while mothballed
- **Then** the first is refused 422 `mothball_interval_required`, the second is refused `asset_status_transition_not_allowed`, and no event row is written

### PEN-38-AC3: standby since date and idle days
- **Given** asset PMP-03 moved to standby on 2026-11-20 and asset RTU-07 mothballed on 2026-12-01
- **When** `GET /assets/idle` runs for the site on 2026-12-15 local
- **Then** PMP-03 shows since 2026-11-20 and 25 idle days, RTU-07 shows since 2026-12-01 and 14 idle days, and in service assets are not listed

### PEN-38-AC4: reports do not miscount
- **Given** 10 assets: 7 in service, 1 standby, 1 mothballed, 1 retired
- **When** the status breakdown and the data quality and compliance KPIs run
- **Then** the mothballed asset appears as its own status, is not counted as in service or out of service, and the structural scan finds no status list that omits it

### PEN-38-AC5: audit written in the same transaction
- **Given** a mothball change with a forced failure after the status update
- **When** the transaction rolls back
- **Then** no status event and no audit row exist; on success the existing status change audit row carries to_status mothballed and the interval

### PEN-38-AC6: return and retire keep their rules
- **Given** a mothballed refrigerant appliance
- **When** it is returned to in service, and separately another is retired from mothballed
- **Then** the first needs no return-to-service sign-off, the second retires and stamps its own retire event as the retention anchor (PEN-16), and neither opens downtime

### PEN-38-AC7: tenant isolation with negative control
- **Given** organization A's mothballed asset and an out-of-site user of A
- **When** an organization B user and the out-of-site user request `GET /assets/idle` and the asset id
- **Then** the asset is absent from both lists and its id answers 404; the existing asset isolation suite negative controls NC1 and NC2 still pass

## Resolution (Run 9 R5)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests b045fa0 (QA, before the code) and the QA fix 3b5867e; code a40422a (checkpoint), bb28c22 (M099 and the R5 backend), 40fe4c2 (screens), a34b9c5 (disclosed amendments K690, K691).
- Suites: unit 2211/2211; structural Run9RoundR5 91/101 red -> 101/101, regression slices 227/228 then 118/118 after the openapi regeneration; integration R5 119/119 red -> 119/119 (isolation 60/60 after the QA fix), Permit|StartGate|Checklist 215/216 (the same test), Document|Asset 269/269, Location|Timeline 86/86, Reminder|Notification 50/50, Report|Kpi|Compliance 155/155, Isolation 1465/1466 then K690 (23/23), Run9.R3|R4|R4Fix|R5 341/341; frontend R5 specs 20 red -> 20/20, full 1999/1999; ng build initial 599.00 kB of 600 kB; E2E run9-r5 first pass 3/3, then 3/3 twice, route sweep 2/2 (staff 104/112, operator 10/11, 0 errors), run9-r1..r4 + assets-r4 + locations-r4 18/18; 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Permits, holds, documents and the mothballed status are RS for Scott (Gate 5: K532-K545, K667-K691). Several screens are API-only in R5 (finding R9-F19). The orchestrator closes after merge.
- This entry: AM-15 closes with this entry.
