---
id: FDA-34
title: "Control reference and type"
module: "Pack D Food (FDA)"
priority: Should
phase: run15
slice: "F2"
round: "R7"
status: Resolved
source: "F2 file row FDA-34 (REG 117.135(c), 117.140(a); SME:WF, MD); grounding G5 (FDA-34)"
tag: PARTIAL
decisions: ["PD1", "PD22", "PD32", "FD1"]
owner-overlap: "FDA-24 (R6, instrument register shows the reference), FDA-35 (flag), FDA-52 (R8, packet cover facts), FDA-54 (R8, reports)"
screens: ["assets (list filter and columns)", "assets/:id (attributes)"]
components: ["attribute_definitions control_ref and control_type", "AssetQueryService attr filter", "ProtectedAttributeGuard"]
---

# FDA-34 - Control reference and type

## Requirement

**Control reference and type.** An asset or PM can carry a preventive control reference (an ID or name from the customer's own food safety plan, which Wrenchwell does not hold) and a control type: process, allergen, sanitation, or other. Acceptance (F2): the field is searchable and appears on records and exports; no plan content is stored unless FDA-38 is used. Priority: Should (Pack-1). Source: 21 CFR 117.135(c)(1)-(3), (c)(6), 117.140(a); SME:WF, MD.

## Grounding

Tag: PARTIAL. Re-verified on main 6bc2978c.

- Effective-dated asset attributes via the manifest key `attribute_definitions` (value types text, choice and others; `protected` flag) are in use (`healthcare.pack.json:2190-2198`, `hvac_refrigerant.pack.json:205-232`; table M092).
- A PM has no custom fields (per grounding, not re-read), so "or PM" is met by reading the asset's reference by join. There is no asset list filter on an attribute (per grounding: `AssetSearch.cs`, `AssetQueryService.cs`).

## Design

- Two protected asset attributes: `control_ref` (text) and `control_type` (choice process, allergen, sanitation, other), set by a person with `assets.edit`; rule, import, API key and AI are refused by `ProtectedAttributeGuard` with the existing audited refusal. A blank is "not set", never zero.
- `GET /assets?attr=<code>:<value>` exact filter (at most 2, unknown code 422) under the caller's site visibility; asset list shows both values with the food pack on.
- PM list and R8 reports read the asset's reference by join. The reference is the customer's own ID; no plan text is stored.
- Defined here and referenced (not redefined) by R6's instrument register.

## SME lens notes

AI persona lenses, not experts; no compliance sign-off. Quality lens (Walter Fontaine persona): the reference must match the customer's plan ID exactly, so it is free text with no format rule [SME]. Planner lens (Marcus Delacroix persona): filter by reference so every asset behind one control can be listed in one query [SME].

## Acceptance

### FDA-34-AC1: set and search by reference
- **Given** Alpha Foods, site Plant 1, pasteurizer PS-01 and chiller CH-02, and Priya Nair with `assets.edit`
- **When** Priya sets `control_ref` "CCP-3" and `control_type` process on PS-01 and CH-02 and lists assets with `attr=control_ref:CCP-3`
- **Then** both assets are returned with the two values shown, and an asset with no value is not returned and shows "not set"

### FDA-34-AC2: rule, import and AI cannot set it (negative)
- **Given** an automation rule, a CSV import row and an AI action each trying to set `control_ref` on PS-01
- **When** each runs
- **Then** each is refused with the audited protected-attribute refusal, the value is unchanged, and a blank value written by a person reads "not set" rather than 0

### FDA-34-AC3: isolation and unknown code
- **Given** Bravo's asset with `control_ref` "CCP-3" and Nadia Cole of Bravo
- **When** Priya lists with `attr=control_ref:CCP-3` and then with `attr=nosuch:1`
- **Then** only Alpha's assets appear, never Bravo's; the unknown code answers 422; control: Nadia's own list shows only Bravo's asset

## Resolution (Run 15 R7)
Resolved in the Run 15 R7 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R7 STOP IDLE); evidence: tests FDA34_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
