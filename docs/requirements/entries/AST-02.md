---
id: AST-02
title: "Equipment tree: parent asset (system, equipment, component)"
module: "Assets and Locations (AST)"
priority: Must
phase: "1a"
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-C-assets-and-locations.md"
decisions: ["A23", "A3", "DC1"]
owner-overlap: "AST-02 owns the equipment tree; AST-01 owns locations"
screens: ["scr-ast-asset-list", "scr-ast-asset-add", "scr-ast-asset-detail"]
components: []
---

# AST-02 - Equipment tree: parent asset (system, equipment, component)

## Requirement

An **equipment tree**: an asset may have a parent asset (system, equipment, component). Every asset has a location; an asset's parent is optional

Priority and source tags in the BR file: Must; CMP 3/4 (Fiix, MaintainX, Limble unlimited hierarchy); SME:AR. Open-question column: DC1.

## SME lens notes

Tags: [V] read in the named file, [SME] AI persona judgment, [INF] inferred, [U] unverified. Personas are AI lenses, not experts; nothing here is legal or compliance sign-off.

- Anil Raman [SME]: an asset's parent need not be in the same location, warn when it differs; moving a parent asset asks whether children follow, default yes (Consult_Anil_Raman s3) [V]
- Rosalie Thibodeaux [SME]: field-created assets need a minimal create (name, location, photo) flagged needs completion (Consult_Rosalie_Thibodeaux s7) [V]

## Acceptance

**Scenario 1: Asset with a location and no parent**
- Given an administrator on Add asset
- When the administrator saves an asset with a location and no parent
- Then the asset is created as a top-level asset and appears in the tree under its location

**Scenario 2: Asset without a location is rejected (negative)**
- Given an administrator creating an asset
- When no location is chosen and the administrator saves
- Then save is refused with a field error on location

**Scenario 3: Parent in another location warns (edge)**
- Given a pump in room 1
- When a component in room 2 is saved with the pump as its parent
- Then the save succeeds after a visible warning that the locations differ, and the warning is recorded

**Scenario 4: Cycle refused (negative)**
- Given asset A is the parent of asset B
- When B is set as the parent of A
- Then save is refused as a cycle and neither asset changes

**Scenario 5: Move a parent asset with children (edge)**
- Given a system with three components
- When the system is moved to another location
- Then the user is asked whether children follow (default yes), the choice is applied in one transaction and one audit event is written on the system

**Scenario 6: Another organization gets 404**
- Given An asset exists in organization A and a user signed in to organization B
- When the user requests /assets/:id with that id (a read, and a write attempt)
- Then the answer is 404 not found with no hint that the record exists, no write happens, and list, search and export of organization B never include it

## Out of scope here

- Failure modes and PM sets on the class tree (S3)
- Component-level work orders (S2)
- Offline use and native-app behavior (1b); this release is online-only (A12)

## Open questions

- DC1: confirm a parent in a different location is a warning, not a block [INF]

## Test notes

backend: closure table and cycle tests. api: parent set, 404 across organizations. e2e: create a system, equipment and component chain.

Every scenario that changes state also expects one audit event in the same unit of work (PLT-22).

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- S1: evidence AssetRecordTests.AST02_S1_S2_GivenAdministrator_WhenSavingWithAndWithoutLocation_ThenTopLevelCreatedAndMissingLocationRefused
- S2: evidence AssetRecordTests.AST02_S1_S2_GivenAdministrator_WhenSavingWithAndWithoutLocation_ThenTopLevelCreatedAndMissingLocationRefused
- S3: evidence AssetRecordTests.AST02_S3_GivenParentInRoom1_WhenComponentSavedInRoom2_ThenWarnedAcknowledgedAndRecorded
- S4: evidence AssetRecordTests.AST02_S4_GivenAParentOfB_WhenBSetAsParentOfA_ThenCycleRefusedAndNothingChanges
- S5: evidence TransferTests.AST17_GivenRequest_WhenApprovedByAnotherAndCompleted_ThenMovesWithChildrenAndFreezes
- S6: evidence AssetIsolationTests.PLT09_AC1_GivenOrgBRecords_WhenOrgAReadsOrWritesByIdThroughApi_Then404IdenticalAndNothingWritten
