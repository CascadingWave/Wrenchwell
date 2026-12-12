---
id: AST-04
title: "Asset browser by location first, with search, filters and QR scan"
module: "Assets and Locations (AST)"
priority: Must
phase: "1a"
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-C-assets-and-locations.md"
decisions: ["A13", "A17", "A12", "DR1"]
owner-overlap: "AST-04 owns the browser; AST-24 owns label codes"
screens: ["scr-ast-asset-list", "scr-ast-scan"]
components: []
---

# AST-04 - Asset browser by location first, with search, filters and QR scan

## Requirement

Asset browser organized by location first, with search, filters and QR scan

Priority and source tags in the BR file: Must; SME:RT. Open-question column: none.

## SME lens notes

Tags: [V] read in the named file, [SME] AI persona judgment, [INF] inferred, [U] unverified. Personas are AI lenses, not experts; nothing here is legal or compliance sign-off.

- Rosalie Thibodeaux [SME]: count the taps; target four taps or fewer to any asset and one tap after first launch to scan (Consult_Rosalie_Thibodeaux s5) [V]
- Anil Raman [SME]: old tags stay searchable (Consult_Anil_Raman s2) [V]

## Acceptance

**Scenario 1: Location tree first**
- Given a signed-in planner who last viewed room 3
- When the planner opens the asset browser
- Then the location tree is shown with room 3 expanded, the search box is ready, and any asset is reachable in four taps or fewer

**Scenario 2: Search by tag, old tag, name, serial or code**
- Given an asset whose tag was changed
- When the user types three or more characters of the old tag
- Then results show tag, name, location and status and include the asset under its current tag

**Scenario 3: No results is not empty (edge)**
- Given assets exist
- When filters match nothing
- Then 'No assets match these filters' is shown with filters visible and clearable, different from 'No assets yet'

**Scenario 4: Retired hidden by default**
- Given a retired asset
- When the user opens the browser, then turns on Show retired
- Then the retired asset is absent by default, then listed with a retired label

**Scenario 5: Scan returns the asset**
- Given a printed label
- When the user taps Scan label and the code decodes
- Then the asset opens in one step with no confirmation

**Scenario 6: Code from another organization (negative)**
- Given a label of organization B
- When a user of organization A scans or types it
- Then 'not found in your organization' is shown and nothing of B is disclosed (404)

## Out of scope here

- Offline browsing and cached last-viewed assets (1b, A12)
- Map view (AST-27)
- Offline use and native-app behavior (1b); this release is online-only (A12)

## Open questions

- Is the 2 s search target on throttled 4G (a target to confirm in the spec) acceptable?

## Test notes

api: search and filters. e2e: browser plus a narrow phone-width viewport. manual: browser matrix for camera scanning (see AST-24).

Every scenario that changes state also expects one audit event in the same unit of work (PLT-22).

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- S1: evidence BrowserAndTimelineTests.AST04_GivenAssets_WhenBrowsingAndFiltering_ThenTreeCountsAndNoResultsDifferFromEmpty
- S2: evidence AssetRecordTests.AST05_S1_S4_GivenTagP101_WhenChangedToP102_ThenIdentityKeptHistoryAuditedAndOldTagFindsIt; assets.spec.ts: 'shows tag, old tag, status as text and flags; Scan label opens the scan screen'
- S3: evidence BrowserAndTimelineTests.AST04_GivenAssets_WhenBrowsingAndFiltering_ThenTreeCountsAndNoResultsDifferFromEmpty
- S4: evidence AssetLifecycleTests.AST16_GivenParentWithActiveChild_WhenRetiring_ThenBlockedUnlessChildrenRetire_AndNeverDeleted
- S5: evidence LabelPrintTests.AST24_S3_GivenPrintedLabelThenTagChanged_WhenScanned_ThenCurrentTagAndReprintRecommended (names AST-04 S5); labels.spec.ts: 'scr-ast-scan (AST-04 S5/S6, AST-24 S4/S6)' (describe block)
- S6: evidence LabelPrintTests.AST04_S6_GivenOrgBLabel_WhenOrgAScansOrTypes_Then404WithNoDisclosure
