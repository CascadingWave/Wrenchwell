---
id: FDA-21
title: "Food-safety relevance tag for facility repairs"
module: "Pack D Food (FDA)"
priority: Should
phase: run15
slice: "F2"
round: "R6"
status: Resolved
source: "F2 file row FDA-21 (F2.4); grounding G4 (FDA-21)"
tag: PARTIAL
decisions: ["FL7 custom fields", "PLT-31 export", "PD1"]
owner-overlap: "FDA-17 (work order types), FDA-54 and R8 (reports, export)"
screens: ["work-orders (list filter)", "work-orders/:id (field)", "reports/food.facility_repairs"]
components: ["food.pack.json custom field food.safety_relevance and work order type food_facility_repair", "PackCustomFieldProvisioner (existing)", "IPackRowSource pack_food_facility_repairs", "report definition food.facility_repairs"]
---

# FDA-21 - Food-safety relevance tag for facility repairs

## Requirement

A work order type or tag marks repair of buildings, fixtures, drains, plumbing, backflow protection and pest-exclusion openings (doors, gaps, screens) as food-safety relevant, so the repairs can be listed and exported with the sanitation records. Acceptance (F2): the tag can be added at request or closeout; a report lists tagged work orders by area and date. Priority: Should (Pack-1). Source: 21 CFR 117.35(a), (c), 117.37(b)(1) to (5) as cited in F2.

## Grounding

Tag: PARTIAL. Source: G4 FDA-21, re-verified where marked.

- Pack custom fields provision work order fields only (text or choice, `required_at` create, start or closeout, per type mapping), enforced at closeout when required (`Work/PackCustomFields.cs:14-60`, re-read); the number of active fields is limited by rule (`workorders.custom_fields_max`, per grounding, not re-read).
- The work order list filters by a custom field value and exports CSV (per grounding, not re-read). A request has no custom fields (applies-to list: asset, location node, work order, stock location; per grounding), so "at request" is not buildable.
- A report needs a code row source (`PackReportSources.Served`, `Reporting/PackReportingHandlers.cs:170-180`, re-read).

## Design

- Custom field `food.safety_relevance` (work order, choice: pest exclusion; building or fixture; drain, plumbing or backflow; other), `required_at` none, every type may carry it; work order type `food_facility_repair` optional. The tag is set at creation, edit or closeout (not at request: stated on the field help).
- Switch-on provisions the field once, found by name; at the org's field limit the provisioner skips it, audits the skip and never fails the switch.
- Row source `pack_food_facility_repairs` (order, area from the location path, date, tag, status), for the caller's sites; definition `food.facility_repairs` with its formula text; a CSV export through the existing work order export.
- `AppliedKeys` does not list `custom_fields` today; R6 verifies the adopt hook and widens it additions-only if needed (spec O1).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Planner lens (Marcus Delacroix persona): a field is enough; do not change the request flow for this [SME]. Safety lens (Walter Fontaine persona): the list must be exportable next to the sanitation records [SME].

## Acceptance

### FDA-21-AC1: tag at closeout, filter and report by area and date
- **Given** Alpha (Bayou Foods, synthetic), Plant 1, the Food pack on, work orders WO-2201 (drain repair, Packing Hall) and WO-2202 (motor swap), and Dana Ortiz
- **When** Dana sets "drain, plumbing or backflow" on WO-2201 at closeout, the planner filters the work order list by the tag, and Lena Hart runs `food.facility_repairs` for January 2027
- **Then** the list returns only WO-2201, the report shows it under Packing Hall with its date, WO-2202 is absent, and the field was never required (closing WO-2202 without it works)

### FDA-21-AC2: provisioning is safe and the report is isolated
- **Given** an org already at its active work order field limit, a second switch-on of the pack, Nadia Cole (administrator of Bravo) and Ravi Menon (Alpha, Plant 2 only)
- **When** the pack is switched on, then on again, and Nadia and Ravi run the report
- **Then** the switch succeeds with the field skipped and an audit row naming the limit (never a failed switch), a second switch-on adds no duplicate field, Nadia sees no Alpha row, Ravi sees no Plant 1 row; control: Lena at Plant 1 sees WO-2201

## Resolution (Run 15 R6)
Resolved in the Run 15 R6 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R6 STOP IDLE); evidence: tests FDA21_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
