---
id: AST-29
title: "Downtime cost rate per asset or class"
module: "Assets and Locations (AST)"
priority: Should
phase: "1a-S"
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-C-assets-and-locations.md"
decisions: ["A5"]
owner-overlap: "AST-29 owns the rate; reports use it later"
screens: ["scr-ast-class-form", "scr-ast-asset-detail"]
components: []
---

# AST-29 - Downtime cost rate per asset or class

## Requirement

**Downtime cost rate** per asset or class, entered by the customer per hour, used to value downtime in reports and shown labeled as the customer's figure

Priority and source tags in the BR file: Should; Panel review 1; SME:RG, AR. Open-question column: none.

## SME lens notes

Tags: [V] read in the named file, [SME] AI persona judgment, [INF] inferred, [U] unverified. Personas are AI lenses, not experts; nothing here is legal or compliance sign-off.

- Source in the BR file: Panel review 1; SME:RG, AR (Raymond Guidry, Anil Raman) [V BR file]. The rate is the customer's figure and is labeled so.

## Acceptance

**Scenario 1: Rate on a class applies to its assets**
- Given a class with a rate of 500 per hour
- When an asset of the class has no rate of its own
- Then the effective rate shown is 500 and is labeled the customer's figure

**Scenario 2: Asset rate overrides class**
- Given a class rate and an asset rate
- When the asset is viewed
- Then the asset rate is effective

**Scenario 3: Negative rate refused (negative)**
- Given Set downtime cost rate
- When a negative value is entered
- Then save is refused with a field error

**Scenario 4: Change is audited and not retroactive (edge)**
- Given a rate in force
- When an administrator changes it
- Then old and new values, who and when are recorded, and earlier downtime valuations are not rewritten

**Scenario 5: Another organization gets 404**
- Given A downtime cost rate exists in organization A and a user signed in to organization B
- When the user requests /assets/:id with that id (a read, and a write attempt)
- Then the answer is 404 not found with no hint that the record exists, no write happens, and list, search and export of organization B never include it

## Out of scope here

- Reports valuing downtime (S5)
- Offline use and native-app behavior (1b); this release is online-only (A12)

## Open questions

- Should valuation use the rate in force at the time? Lean yes, effective-dated [INF]

## Test notes

backend: effective-rate resolution. api: set rate. e2e: set on a class then view on an asset.

Every scenario that changes state also expects one audit event in the same unit of work (PLT-22).

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- S1: evidence AssetLifecycleTests.AST29_GivenClassRate_WhenAssetRateSetAndChanged_ThenOverridesAuditedAndNotRetroactive; CatalogTests.AST09_AC2_GivenClassWithDefaults_WhenSaved_ThenDefaultsAvailableToAssetsAndAudited; CatalogTests.AST29_AC1_AC4_GivenClassRate_WhenChanged_ThenNewRowOldKeptAndAudited
- S2: evidence AssetLifecycleTests.AST29_GivenClassRate_WhenAssetRateSetAndChanged_ThenOverridesAuditedAndNotRetroactive
- S3: evidence AssetLifecycleTests.AST29_GivenClassRate_WhenAssetRateSetAndChanged_ThenOverridesAuditedAndNotRetroactive; CatalogTests.AST09_AST29_AC3_GivenInvalidClass_WhenSaved_ThenFieldErrorsAndNothingWritten; locations.spec.ts: 'parses the downtime rate: blank, number, negative, too many decimals, not a number (AST-29 AC3)'
- S4: evidence AssetLifecycleTests.AST29_GivenClassRate_WhenAssetRateSetAndChanged_ThenOverridesAuditedAndNotRetroactive; CatalogTests.AST29_AC1_AC4_GivenClassRate_WhenChanged_ThenNewRowOldKeptAndAudited
- S5: evidence StructureIsolationTests.PLT09_GivenOrganizationB_WhenAUsesItsIdsThroughApi_Then404AndNoWrite
