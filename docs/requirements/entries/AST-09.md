---
id: AST-09
title: "Asset class with defaults; empty class library"
module: "Assets and Locations (AST)"
priority: Must
phase: "1a"
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-C-assets-and-locations.md"
decisions: ["A9", "DC4"]
owner-overlap: "AST-09 owns classes; PLT-36 custom fields supply field definitions"
screens: ["scr-ast-class-list", "scr-ast-class-form", "scr-ast-asset-add", "ref-plt-custom-fields"]
components: []
---

# AST-09 - Asset class with defaults; empty class library

## Requirement

Every asset belongs to an **asset class**. A class defines default fields, checklists, PM sets, failure-mode lists and criticality. The product ships an empty class library; the licensee fills it

Priority and source tags in the BR file: Must; CMP 2/4 (Fiix categories, Limble templates); SME:AR; RES 11. Open-question column: DC4.

## SME lens notes

Tags: [V] read in the named file, [SME] AI persona judgment, [INF] inferred, [U] unverified. Personas are AI lenses, not experts; nothing here is legal or compliance sign-off.

- Anil Raman [SME]: block deleting a class in use, retire it instead (Consult_Anil_Raman s8 scenario 10) [V]
- Rosalie Thibodeaux [SME]: required detail must not stop a minimal field create (Consult_Rosalie_Thibodeaux s7) [V]

## Acceptance

**Scenario 1: Library ships empty**
- Given a new organization
- When an administrator opens the class list
- Then the empty state is shown with a next step and no seeded classes

**Scenario 2: Class defaults pre-fill**
- Given a class with default fields and criticality
- When a user adds an asset of that class
- Then the defaults are pre-filled and editable

**Scenario 3: Asset must have a class (negative)**
- Given Add asset in full (not quick) mode
- When no class is chosen and the user saves
- Then save is refused with a field error on class

**Scenario 4: Class in use cannot be deleted (edge)**
- Given a class used by assets
- When an administrator looks to remove it
- Then no delete exists; Retire class is offered and existing assets keep the class

**Scenario 5: Checklists, PM sets, failure modes are deferred**
- Given the S1 build
- When an administrator opens the class form
- Then the form offers default fields, naming convention, criticality and downtime cost rate, and states that checklists, PM sets and failure-mode lists arrive with later releases

**Scenario 6: Another organization gets 404**
- Given An asset class exists in organization A and a user signed in to organization B
- When the user requests /assets/classes/:id with that id (a read, and a write attempt)
- Then the answer is 404 not found with no hint that the record exists, no write happens, and list, search and export of organization B never include it

## Out of scope here

- Checklists, PM sets and failure-mode lists on a class (S3 hooks; partial deferral recorded in the traceability matrix)
- Offline use and native-app behavior (1b); this release is online-only (A12)

## Open questions

- None beyond the recorded partial deferral

## Test notes

backend: class defaults service. api: class CRUD and retire. e2e: create a class then an asset of it.

Every scenario that changes state also expects one audit event in the same unit of work (PLT-22).

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- S1: evidence CatalogTests.AST09_AC1_AST10_AC1_GivenNewOrganization_WhenOpeningClassesAndScale_ThenEmptyLibraryAndDefaultScale
- S2: evidence AssetRecordRulesTests.AST09_S2_GivenDefaultJson_WhenShown_ThenPlainText
- S3: evidence R6dAssetGapTests.AST09_S3_GivenFullAddAsset_WhenSavedWithoutClass_ThenRefusedAtClassField
- S4: evidence CatalogTests.AST09_AC4_GivenClassInUse_WhenRetired_ThenKeptOnAssetsAndNotSelectable
- S5: deviation (D77) - deferred by the scenario's own text: checklists, PM sets and failure-mode lists arrive with later releases (no named test for the class-form notice); follow-on: later slices with PM and failure codes; decision D77
- S6: evidence StructureIsolationTests.PLT09_GivenOrganizationB_WhenAUsesItsIdsThroughApi_Then404AndNoWrite
