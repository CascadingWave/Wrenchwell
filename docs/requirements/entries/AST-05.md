---
id: AST-05
title: "Permanent system ID, changeable tag, separate manufacturer, model, serial"
module: "Assets and Locations (AST)"
priority: Must
phase: "1a"
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-C-assets-and-locations.md"
decisions: ["A4", "DC3"]
owner-overlap: "AST-05 owns identity; AST-06 owns warnings"
screens: ["scr-ast-asset-list", "scr-ast-asset-add", "scr-ast-asset-detail"]
components: []
---

# AST-05 - Permanent system ID, changeable tag, separate manufacturer, model, serial

## Requirement

Every asset has a **permanent system ID** and a **human tag** that can change; manufacturer, model and serial number are separate fields

Priority and source tags in the BR file: Must; SME:AR, GH; RES 8. Open-question column: DC3.

## SME lens notes

Tags: [V] read in the named file, [SME] AI persona judgment, [INF] inferred, [U] unverified. Personas are AI lenses, not experts; nothing here is legal or compliance sign-off.

- Anil Raman [SME]: tag unique per org among non-retired assets, normalized; serial is warn-only with acknowledgement; tag history kept (Consult_Anil_Raman s2) [V]
- Rosalie Thibodeaux [SME]: block duplicate tags within a site, warn elsewhere, never leave a technician unable to proceed (Consult_Rosalie_Thibodeaux s7) [V]. Disagreement recorded; the arch brief amendment chose unique per organization.

## Acceptance

**Scenario 1: System ID is permanent**
- Given an asset created with tag P-101
- When an administrator changes the tag to P-102
- Then the system ID and short code are unchanged, the tag history lists P-101, and the change is audited with old and new value

**Scenario 2: Duplicate tag refused (negative)**
- Given an active asset tagged P-101
- When another asset is saved with the tag 'p-101 '
- Then save is refused because tags compare after trimming and ignoring case

**Scenario 3: Tag reuse after retire (edge)**
- Given P-101 held only by a retired asset
- When a new asset takes P-101
- Then save succeeds, and a scan of the old label still resolves by system code

**Scenario 4: Old tag still finds the asset**
- Given a tag changed from P-101 to P-102
- When a user searches P-101
- Then the asset is found and shows its current tag

**Scenario 5: Duplicate serial warns**
- Given an asset with serial SN-9
- When another asset is saved with SN-9
- Then a warning appears, the user may continue after acknowledging, and the acknowledgement is recorded

**Scenario 6: Another organization gets 404**
- Given An asset exists in organization A and a user signed in to organization B
- When the user requests /assets/:id with that id (a read, and a write attempt)
- Then the answer is 404 not found with no hint that the record exists, no write happens, and list, search and export of organization B never include it

## Out of scope here

- Naming conventions (AST-06)
- Offline use and native-app behavior (1b); this release is online-only (A12)

## Open questions

- DC3: confirm Rosalie's site-level blocking view against the per-organization ruling [INF]

## Test notes

backend: normalization and unique index per organization. api: tag change. e2e: change a tag and search the old tag.

Every scenario that changes state also expects one audit event in the same unit of work (PLT-22).

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- S1: evidence AssetRecordTests.AST05_S1_S4_GivenTagP101_WhenChangedToP102_ThenIdentityKeptHistoryAuditedAndOldTagFindsIt
- S2: evidence AssetRecordTests.AST05_S2_S3_PLT09_AC6_GivenLiveTag_WhenDuplicateSaved_ThenRefused_OtherOrgAllowed_AndReusableAfterRetire; AssetRulesTests.AST05_S2_GivenTagVariants_WhenNormalized_ThenEqual; LabelAndBadgeRulesTests.AST05_GivenTagWithSpacesAndCase_ThenNormalizedLikeTheAssetRule
- S3: evidence AssetRecordTests.AST05_S2_S3_PLT09_AC6_GivenLiveTag_WhenDuplicateSaved_ThenRefused_OtherOrgAllowed_AndReusableAfterRetire; LabelPrintTests.AST05_S3_GivenTagReusedAfterRetire_WhenOldLabelScanned_ThenResolvesBySystemCode
- S4: evidence AssetRecordTests.AST05_S1_S4_GivenTagP101_WhenChangedToP102_ThenIdentityKeptHistoryAuditedAndOldTagFindsIt
- S5: evidence AssetRecordTests.AST05_S5_AST06_GivenDuplicates_WhenSaving_ThenWarnAcknowledgeAndRecordDataQuality; AssetRulesTests.AST05_S5_GivenSerial_WhenNormalized_ThenPlaceholdersDropped
- S6: evidence AssetIsolationTests.PLT09_AC1_GivenOrgBRecords_WhenOrgAReadsOrWritesByIdThroughApi_Then404IdenticalAndNothingWritten
