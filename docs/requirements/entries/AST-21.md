---
id: AST-21
title: "Warranty records with expiry alert"
module: "Assets and Locations (AST)"
priority: Should
phase: "1a-S"
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-C-assets-and-locations.md"
decisions: ["A14", "A22"]
owner-overlap: "AST-21 owns warranties; PLT-27 delivers the notification"
screens: ["scr-ast-asset-detail"]
components: []
---

# AST-21 - Warranty records with expiry alert

## Requirement

**Warranty** records: provider, start, end, terms, documents; multiple per asset; alert before expiry

Priority and source tags in the BR file: Should; CMP 3/4; SME:MD, AR. Open-question column: none.

## SME lens notes

Tags: [V] read in the named file, [SME] AI persona judgment, [INF] inferred, [U] unverified. Personas are AI lenses, not experts; nothing here is legal or compliance sign-off.

- Assets spec: several warranties per asset; expiry never deletes one (FunctionalSpec_Wrenchwell_Assets_v1, asset detail) [V spec]

## Acceptance

**Scenario 1: Several warranties per asset**
- Given an asset
- When a user adds two warranties with provider, start, end, terms and a document
- Then both are listed on the Warranties tab

**Scenario 2: Alert once before expiry**
- Given a warranty with a lead time of 30 days
- When the daily job runs on the day the lead time is reached and again the next day
- Then one notification is raised, not repeated

**Scenario 3: End before start refused (negative)**
- Given Add warranty
- When the end date is earlier than the start
- Then save is refused with a field error

**Scenario 4: Expired stays (edge)**
- Given an expired warranty
- When a user opens the asset
- Then the warranty remains, labelled expired, and is not deleted

**Scenario 5: Another organization gets 404**
- Given A warranty exists in organization A and a user signed in to organization B
- When the user requests /assets/:id with that id (a read, and a write attempt)
- Then the answer is 404 not found with no hint that the record exists, no write happens, and list, search and export of organization B never include it

## Out of scope here

- Warranty claim workflow
- Offline use and native-app behavior (1b); this release is online-only (A12)

## Open questions

- The default lead time is a lean; confirm with a practitioner [INF]

## Test notes

backend: batch alert idempotency with a fake clock. api: CRUD. e2e: add a warranty.

Every scenario that changes state also expects one audit event in the same unit of work (PLT-22).

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- S1: evidence WarrantyTests.AST21_S1_GivenAsset_WhenTwoWarrantiesAdded_ThenBothListedWithTheirDocuments
- S2: evidence AssetRecordRulesTests.AST21_S2_GivenWarranty_WhenDedupeKeyBuilt_ThenPerWarrantyEndAndLeadTime; WarrantyTests.AST21_S2_GivenLeadTime30_WhenDailyJobRunsOnTheDayAndTheNextDay_ThenOneNotificationNotRepeated
- S3: evidence WarrantyTests.AST21_S3_GivenAddWarranty_WhenEndBeforeStart_ThenRefusedWithFieldError; asset-records.spec.ts: 'AST-21 S3 and AST-20 S3: end before start and a quantity of 0 or less are field errors'
- S4: evidence WarrantyTests.AST21_S4_GivenExpiredWarranty_WhenAssetOpened_ThenItRemainsLabelledExpired
- S5: evidence AssetRecordIsolationTests.PLT09_AC1_GivenOrgBAssetRecords_WhenOrgAReadsOrWritesByIdThroughApi_Then404IdenticalAndNothingWritten
