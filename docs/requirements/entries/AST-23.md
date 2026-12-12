---
id: AST-23
title: "Cost of ownership per asset"
module: "Assets and Locations (AST)"
priority: Should
phase: "1a-S"
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-C-assets-and-locations.md"
decisions: ["A15"]
owner-overlap: "AST-23 owns the calculation; work-order cost lines arrive from S2"
screens: ["scr-ast-asset-detail"]
components: []
---

# AST-23 - Cost of ownership per asset

## Requirement

**Cost of ownership** per asset from labor, parts and other costs on its work orders

Priority and source tags in the BR file: Should; CMP 4/4 stated in some form; SME:AR. Open-question column: none.

## SME lens notes

Tags: [V] read in the named file, [SME] AI persona judgment, [INF] inferred, [U] unverified. Personas are AI lenses, not experts; nothing here is legal or compliance sign-off.

- Anil Raman [SME]: computed, not stored (Consult_Anil_Raman s1) [V]

## Acceptance

**Scenario 1: Asset-side values shown**
- Given an asset with purchase cost and replacement value
- When a user opens the Cost tab
- Then the values are shown with the customer's downtime cost rate

**Scenario 2: Missing work-order costs are not zero (edge)**
- Given the S1 build with no work orders
- When a user views cost of ownership
- Then work-order cost lines are marked 'provided with work orders', not shown as 0

**Scenario 3: Total from lines when they exist**
- Given labor, parts and other cost lines registered by a later release
- When the Cost tab is opened
- Then cost of ownership sums the lines and shows each part

**Scenario 4: Cost data respects site scope (negative)**
- Given a user without the asset's site
- When they request the Cost tab
- Then access is refused and no data is returned

**Scenario 5: Another organization gets 404**
- Given Cost of ownership exists in organization A and a user signed in to organization B
- When the user requests /assets/:id with that id (a read, and a write attempt)
- Then the answer is 404 not found with no hint that the record exists, no write happens, and list, search and export of organization B never include it

## Out of scope here

- Work-order cost lines (S2)
- Reports (S5)
- Offline use and native-app behavior (1b); this release is online-only (A12)

## Open questions

- None

## Test notes

backend: calculation with and without sources. api: cost endpoint. e2e: Cost tab states.

Every scenario that changes state also expects one audit event in the same unit of work (PLT-22).

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- S1: evidence AssetSectionTests.AST23_S1_S3_GivenAssetValuesAndDowntime_WhenCostTabOpened_ThenValuesShownAndTotalMatchesDefinition
- S2: evidence AssetRecordRulesTests.AST23_S2_S3_GivenAssetValues_WhenLinesBuilt_ThenWorkOrderLinesMarkedAndTotalFromIncludedLines; AssetSectionTests.AST23_S2_GivenNoWorkOrders_WhenCostViewed_ThenWorkOrderLinesMarkedNotZero
- S3: evidence AssetRecordRulesTests.AST23_S2_S3_GivenAssetValues_WhenLinesBuilt_ThenWorkOrderLinesMarkedAndTotalFromIncludedLines; AssetSectionTests.AST23_S1_S3_GivenAssetValuesAndDowntime_WhenCostTabOpened_ThenValuesShownAndTotalMatchesDefinition
- S4: evidence AssetSectionTests.AST23_S4_GivenUserWithoutAssetsSite_WhenCostRequested_ThenRefusedAndNoData
- S5: evidence AssetRecordIsolationTests.PLT09_AC1_GivenOrgBAssetRecords_WhenOrgAReadsOrWritesByIdThroughApi_Then404IdenticalAndNothingWritten
