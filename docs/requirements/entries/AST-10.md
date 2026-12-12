---
id: AST-10
title: "Criticality scale with consequence text"
module: "Assets and Locations (AST)"
priority: Should
phase: "1a-S"
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-C-assets-and-locations.md"
decisions: ["A9", "DC2"]
owner-overlap: "AST-10 owns the criticality scale"
screens: ["scr-ast-class-form", "scr-ast-asset-add", "scr-ast-asset-detail", "ref-ast-criticality"]
components: []
---

# AST-10 - Criticality scale with consequence text

## Requirement

**Criticality** on a configurable scale (default A, B, C) with the consequence of failure written beside each level; drives priority, PM and spare-part stocking rules

Priority and source tags in the BR file: Should; CMP 1/4 (Fiix); SME:AR. Open-question column: DC2.

## SME lens notes

Tags: [V] read in the named file, [SME] AI persona judgment, [INF] inferred, [U] unverified. Personas are AI lenses, not experts; nothing here is legal or compliance sign-off.

- Anil Raman [SME]: the asset stores the level id, not the letter; editing the scale (removing C) while assets use it must not orphan them (Consult_Anil_Raman s1, s8) [V]

## Acceptance

**Scenario 1: Default scale**
- Given a new organization
- When an administrator opens the criticality scale
- Then levels A, B and C exist, each with a consequence-of-failure text to fill in

**Scenario 2: Consequence shown beside the level**
- Given a scale with consequence texts
- When a user picks a criticality on an asset
- Then the written consequence is shown beside the chosen level

**Scenario 3: Make a level inactive while in use (edge)**
- Given assets using level C
- When the administrator makes level C inactive
- Then assets keep level C, shown as inactive, the change is audited, and the level cannot be removed while in use

**Scenario 4: Only administrators maintain the scale (negative)**
- Given a planner
- When they try to edit the scale
- Then the edit is unavailable and an API call returns 403

**Scenario 5: Drives priority, PM and stocking later**
- Given the S1 build
- When criticality is set on an asset
- Then the value is stored and queryable; the priority, PM and stocking rules that use it arrive with later releases

**Scenario 6: Another organization gets 404**
- Given A criticality level exists in organization A and a user signed in to organization B
- When the user requests /assets/criticality with that id (a read, and a write attempt)
- Then the answer is 404 not found with no hint that the record exists, no write happens, and list, search and export of organization B never include it

## Out of scope here

- Rules that use criticality to drive priority, PM or stocking (S2 to S4)
- Offline use and native-app behavior (1b); this release is online-only (A12)

## Open questions

- None

## Test notes

backend: scale and referential rules. api: scale maintenance. e2e: choose criticality on add asset.

Every scenario that changes state also expects one audit event in the same unit of work (PLT-22).

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- S1: evidence CatalogTests.AST09_AC1_AST10_AC1_GivenNewOrganization_WhenOpeningClassesAndScale_ThenEmptyLibraryAndDefaultScale
- S2: evidence assets.spec.ts: 'runs the check, shows each warning at its field, needs the acknowledgement, then creates with the acknowledged codes'
- S3: evidence CatalogTests.AST10_AC3_AC4_GivenLevelInUse_WhenMadeInactive_ThenAssetsKeepItAndPlannerGets403
- S4: evidence CatalogTests.AST10_AC3_AC4_GivenLevelInUse_WhenMadeInactive_ThenAssetsKeepItAndPlannerGets403
- S5: deviation (D77) - deferred by the scenario's own text: the priority, PM and stocking rules that use criticality arrive with later releases (storing and querying criticality is covered by the AST-10 S1-S4 tests); follow-on: later slices (work orders, PM, stocking); decision D77
- S6: evidence StructureIsolationTests.PLT09_GivenOrganizationB_WhenAUsesItsIdsThroughApi_Then404AndNoWrite
