---
id: AST-06
title: "Naming convention per class and duplicate warnings"
module: "Assets and Locations (AST)"
priority: Should
phase: "1a-S"
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-C-assets-and-locations.md"
decisions: ["DC3", "A4"]
owner-overlap: "AST-06 supplies signals; RPT-18 owns the data-quality view (panel review 1 section 3)"
screens: ["scr-ast-class-form", "scr-ast-asset-add", "scr-ast-dq-list", "scr-ast-import-wizard"]
components: []
---

# AST-06 - Naming convention per class and duplicate warnings

## Requirement

A **naming convention** can be set per asset class; the system warns on duplicates (same serial number; similar name in the same location and class)

Priority and source tags in the BR file: Should; RES 6, 8; SME:AR. Open-question column: DC3.

## SME lens notes

Tags: [V] read in the named file, [SME] AI persona judgment, [INF] inferred, [U] unverified. Personas are AI lenses, not experts; nothing here is legal or compliance sign-off.

- Anil Raman [SME]: warn on normalized-equal or trigram-similar name in the same location and class, never hard-block; warnings are data-quality items (Consult_Anil_Raman s2) [V]
- Rosalie Thibodeaux [SME]: warnings must not block in the field (Consult_Rosalie_Thibodeaux s7) [V]

## Acceptance

**Scenario 1: Convention set on a class**
- Given an administrator on the class form
- When a naming convention is saved for the class
- Then new assets of the class are checked against it on save and the change is audited

**Scenario 2: Similar name warns, does not block**
- Given a pump named 'Feed Pump 1' in room 3, class Pump
- When another asset 'feed pump 1' is saved in the same location and class
- Then a warning shows, the user continues after acknowledging, and a data-quality item is listed

**Scenario 3: Same name in a different location is allowed (edge)**
- Given 'Feed Pump 1' in room 3
- When the same name is saved in room 4
- Then no warning is raised

**Scenario 4: Import raises the same warnings**
- Given a CSV with a duplicate serial
- When a dry run executes
- Then the row is reported with a warning and no data-quality item is created until the batch is committed

**Scenario 5: Data-quality items are organization-scoped (negative)**
- Given items in organization A
- When a user of organization B opens the list or an item id
- Then B sees none of A's items and an item id of A answers 404

## Out of scope here

- Data-quality dashboards (RPT-18, S5)
- Offline use and native-app behavior (1b); this release is online-only (A12)

## Open questions

- DC3: the exact similarity threshold (trigram) is a lean and needs a practitioner check [INF]

## Test notes

backend: similarity function. api: warning payload. e2e: acknowledge a warning.

Every scenario that changes state also expects one audit event in the same unit of work (PLT-22).

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- S1: evidence AssetRecordTests.AST05_S5_AST06_GivenDuplicates_WhenSaving_ThenWarnAcknowledgeAndRecordDataQuality; CatalogRulesTests.AST06_GivenValidPattern_WhenParsed_ThenNoError; CatalogTests.AST06_AC1_GivenNamingConvention_WhenCheckingNames_ThenSuggestionAndFit
- S2: evidence AssetRecordTests.AST05_S5_AST06_GivenDuplicates_WhenSaving_ThenWarnAcknowledgeAndRecordDataQuality; AssetRulesTests.AST06_S2_GivenNames_WhenKeyed_ThenSimilarityDecided
- S3: evidence AssetRecordTests.AST05_S5_AST06_GivenDuplicates_WhenSaving_ThenWarnAcknowledgeAndRecordDataQuality
- S4: evidence ImportTests.AST06_S4_GivenDuplicateSerial_WhenDryRunThenCommit_ThenWarningAndDataQualityItemOnlyAfterCommit
- S5: evidence AssetIsolationTests.PLT09_AC1_GivenOrgBRecords_WhenOrgAReadsOrWritesByIdThroughApi_Then404IdenticalAndNothingWritten
