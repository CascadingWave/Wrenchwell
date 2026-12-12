---
id: AST-18
title: "Install, purchase dates, purchase cost, replacement value, supplier"
module: "Assets and Locations (AST)"
priority: Should
phase: "1a-S"
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-C-assets-and-locations.md"
decisions: ["DC5"]
owner-overlap: "AST-18 owns the values; no accounting in version one"
screens: ["scr-ast-asset-add", "scr-ast-asset-detail"]
components: []
---

# AST-18 - Install, purchase dates, purchase cost, replacement value, supplier

## Requirement

Install date, purchase date, purchase cost and replacement asset value; supplier. No depreciation or accounting in version one

Priority and source tags in the BR file: Should; CMP 3/4 depreciation stated; SME:AR, MD, GH; SMRP metric uses replacement value (secondary). Open-question column: DC5.

## SME lens notes

Tags: [V] read in the named file, [SME] AI persona judgment, [INF] inferred, [U] unverified. Personas are AI lenses, not experts; nothing here is legal or compliance sign-off.

- Anil Raman [SME]: values only, no depreciation (DC5, BR file) [V BR file]

## Acceptance

**Scenario 1: Save commercial values**
- Given Add asset
- When the user enters install and purchase dates, purchase cost, replacement value and supplier
- Then the values are saved and shown on the Commercial tab, and each change is audited

**Scenario 2: Purchase after install is flagged (edge)**
- Given an asset
- When a purchase date later than the install date is entered
- Then a validation warning is shown and, if kept, recorded as a data-quality item

**Scenario 3: Negative cost refused (negative)**
- Given an asset
- When a negative purchase cost is entered
- Then save is refused with a field error

**Scenario 4: No depreciation**
- Given the Cost tab
- When a user views it
- Then there is no depreciation or accounting field or calculation

**Scenario 5: Another organization gets 404**
- Given An asset's commercial data exists in organization A and a user signed in to organization B
- When the user requests /assets/:id with that id (a read, and a write attempt)
- Then the answer is 404 not found with no hint that the record exists, no write happens, and list, search and export of organization B never include it

## Out of scope here

- Depreciation and accounting (later)
- Offline use and native-app behavior (1b); this release is online-only (A12)

## Open questions

- USD only by product decision [V SME prompt]; confirm no other currency is expected

## Test notes

backend: validation. api: field round trip. e2e: fill the Commercial tab.

Every scenario that changes state also expects one audit event in the same unit of work (PLT-22).

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- S1: evidence AssetRecordTests.AST11_AST18_GivenAsset_WhenFlagAndCommercialValuesChange_ThenIndependentAuditedAndValidated
- S2: evidence AssetRecordTests.AST11_AST18_GivenAsset_WhenFlagAndCommercialValuesChange_ThenIndependentAuditedAndValidated
- S3: evidence AssetRecordTests.AST11_AST18_GivenAsset_WhenFlagAndCommercialValuesChange_ThenIndependentAuditedAndValidated
- S4: evidence AssetSectionTests.AST18_S4_GivenAssetWithCommercialValues_WhenDetailAndCostRead_ThenNoDepreciationOrAccountingField
- S5: evidence AssetIsolationTests.AST18_S5_GivenAssetOfBWithCommercialValues_WhenOrgAReadsOrWrites_Then404AndValuesUnchanged
