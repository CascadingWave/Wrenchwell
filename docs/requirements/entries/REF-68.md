---
id: REF-68
title: "Data-quality items for the pack, derived with owner, age and link"
module: "Pack C Refrigerant (REF)"
priority: Should
phase: run14
slice: "F5"
round: "R7"
status: Resolved
source: "F5 file row REF-68; grounding G5 (REF-68), G2 (F5-REF-15-2); Run 14 Addendum RR25"
tag: NET-NEW
decisions: ["RR25", "DG6", "AST-07"]
owner-overlap: "REF-04/07 (appliance attributes, R1), REF-15 (cylinders, R2), REF-14 (receipt documentation, R2), REF-38/RR11 (recompute-found exceedance task, R4), REF-60 (certification stamp, R6), M215 late_entry"
screens: ["Data quality list (reports screen)", "Dashboard tile refrigerant.data_quality_open"]
components: ["IPackReportSource pack_data_quality", "owner derivation", "refrigerant.pack.json report_definitions and dashboard_tiles"]
---

# REF-68 - Data-quality items for the pack, derived with owner, age and link

## Requirement

Items for: missing full charge, category or installation date; rule set undetermined; additions with no cylinder; late entries; unreconciled cylinders; contractor documentation overdue; certification missing on a record. Each item has an owner and age and links to the record.

Priority (F5 file): Should (Pack-1). Source (F5 file): DG6; AST-07; SME:CL. Open question: none.

## Grounding

Tag: NET-NEW (derived; the persisted table is closed to packs).

- `app.data_quality_item` columns: kind, subject_type, subject_id, detected_at, detected_by_kind, detail jsonb, status, status_reason, resolved_at (`Data/Generated/Entities.g.cs:1747-1765`). Kinds are a closed DB CHECK of 10 (`M018_AssetsDataQualityKinds.sql:3-4`, `M051_Inspections.sql:142-147`), constants `Modules.Assets/DataQuality.cs:12-33`, recorder `DataQualityRecorder` (:40-60) one live item per kind and subject, dashboard `Modules.Reporting/DataQualityDashboard.cs:20,47`.
- F5-REF-68-1: no owner column; owner is derived at read time. F5-REF-68-2: derived source `pack_data_quality` (RR25) over widening the CHECK (G2 floated the widening; RR25 overrides): most items are queries over rows others own and clear themselves when fixed; cylinder items have no asset subject, which the derived source handles. F5-REF-68-3: `late_entry`, `late_reason` on `pack_record` (M215); certification missing is stamp absence (REF-60).
- No migration. The Fleet precedent is a report source (`pack_fleet_board`).

## Design

- Source `pack_data_quality`, `refrigerant.view` at the row's site, columns `kind`, `subject_label`, `site`, `owner`, `owner_source`, `age_days`, `basis_date`, `link`. Kinds (codes in content): `missing_full_charge`, `missing_category`, `missing_install_date`, `rule_set_undetermined`, `addition_no_cylinder`, `late_entry`, `unreconciled_cylinder`, `contractor_docs_overdue`, `certification_missing`, `import_pending_acceptance`, `exceedance_found_by_recompute`.
- Conditions: appliance protected attribute blank or `undetermined` (a blank full charge is "unknown", never zero, RR3); transaction of type addition with no cylinder and no "no cylinder" reason; pack record with `late_entry` true; cylinder with an unreconciled event past the site tolerance (R2 setting); contractor service whose paperwork receipt date is blank past the admin days; performer stamp absent on a regulated record (R6); imported rows pending (REF-69); recompute-found exceedance task open (RR11).
- Owner: record or transaction creator; for an appliance condition the appliance owner attribute, else the equipment asset's responsible person, else "unassigned" with `owner_source` showing which rule applied. Never silently the site manager. Age: DB `now()` minus `basis_date` (appliance `created_at`, transaction `recorded_at`, record `created_at`, cylinder event date, document due date, record date), in whole days; basis shown.
- No acknowledge, snooze or manual close (a regulated gap must not be hidable); an item clears only when its condition clears. No row is written; no audit row for reads.
- Tile `refrigerant.data_quality_open` counts open items by kind; "Not set up" when the pack is off.
- Retained from G2: persisted kinds are NOT created; the existing assets DQ dashboard is unchanged. RS: isolation (RLS and site scope; hidden record types follow the visibility seam).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Refrigerant coordinator [SME:CL, INF]: missing full charge is the item that makes every number on the page unreliable; list it first and let it be fixed in one click.
- Technician [SME, INF]: do not show me a list of other people's problems with my name on it; owner must be traceable to who made the record.

## Acceptance

### REF-68-AC1: missing full charge, owner, age and link (source acceptance)
- **Given** appliance RTU-7 at Plant 1 created 2027-02-01 by Maria Ortega with no full charge, and today 2027-03-15
- **When** Dev Patel opens the refrigerant data-quality list
- **Then** an item `missing_full_charge` for RTU-7 shows owner "Maria Ortega" (`owner_source` creator), age 42 days, a link to the appliance record, and the rate result for RTU-7 elsewhere reads "unknown", not zero

### REF-68-AC2: late entry and no cylinder
- **Given** a regulated pack record with `late_entry` true and a posted addition with no cylinder and no "no cylinder" reason
- **When** the list loads
- **Then** both appear with their creators as owners and their record links; fixing the addition by a person's addendum naming the cylinder (R2) makes the second item disappear on the next read

### REF-68-AC3: items clear themselves and cannot be dismissed
- **Given** an open `missing_category` item for RTU-9
- **When** Hannah Pruitt (planner) tries `POST /reports/.../items/{id}/dismiss` and a person with `refrigerant.edit` sets the category
- **Then** the dismiss route does not exist (404) and the item is gone after the category is saved; the audit row is the attribute change, not a data-quality status change

### REF-68-AC4: certification missing and contractor documentation overdue
- **Given** a regulated record with no performer stamp and a contractor service with receipt date blank 40 days after service (admin limit 30)
- **When** the list loads
- **Then** `certification_missing` and `contractor_docs_overdue` appear with the days over the limit, and a record of the same kinds in Bravo is invisible to Alpha users (404 on a deep link)

### REF-68-AC5: no owner can be found
- **Given** an appliance with no owner attribute, no responsible person on the equipment asset and a creator who is deactivated
- **When** the list loads
- **Then** `owner` is "Unassigned" with `owner_source` "none", the item still appears, and the creator's name is shown as a former user only if the caller may see deactivated users

### REF-68-AC6: isolation and concurrency (negative control, replay)
- **Given** Alpha items at Plant 1 and Plant 2, a Plant 1 only user, and a Bravo administrator
- **When** the Plant 1 user, the Bravo administrator and the Alpha administrator each load the list twice in parallel with a record being fixed in between
- **Then** the Plant 1 user sees Plant 1 items only, the Bravo administrator sees none of Alpha, both parallel reads are consistent snapshots (no partial row), and NC1 (Plant 1 user, 200) and NC2 (Alpha admin, 200) pass; no table was written

## Deferred

Persisted data-quality kinds and the assets dashboard integration; email digests of items (notification type is not added in R7); owner reassignment.
