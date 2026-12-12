---
id: AST-03
title: "Roll-up of history from component to location"
module: "Assets and Locations (AST)"
priority: Must
phase: "1a"
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-C-assets-and-locations.md"
decisions: ["A23", "A15", "DC1"]
owner-overlap: "AST-03 owns roll-up; reporting items consume it later"
screens: ["scr-ast-location-detail", "scr-ast-asset-detail", "scr-ast-timeline"]
components: []
---

# AST-03 - Roll-up of history from component to location

## Requirement

Work orders roll up from component to equipment to system to location for reporting; asset history can be viewed at any level

Priority and source tags in the BR file: Must; SME:MD, AR. Open-question column: none.

## SME lens notes

Tags: [V] read in the named file, [SME] AI persona judgment, [INF] inferred, [U] unverified. Personas are AI lenses, not experts; nothing here is legal or compliance sign-off.

- Anil Raman [SME]: the closure table makes roll-up one indexed join; roll-up must say which tree snapshot it uses (current or as at the event); events carry location_id_at_time (Consult_Anil_Raman s3, s7) [V]

## Acceptance

**Scenario 1: Roll up from a system**
- Given a system with two components and events on each
- When the user opens the system timeline with the level set to this item and everything below
- Then events from the system and both components appear together ordered by when they happened, and the screen names the tree basis used

**Scenario 2: This item only**
- Given the same system
- When the user sets the level to this item only
- Then only the system's own events appear

**Scenario 3: Roll up to a location with a moved asset (edge)**
- Given a room containing assets, and one asset moved out last month
- When the user opens the room timeline with everything below
- Then under the current tree basis the moved asset's events are excluded; under the as-at-event basis they are included for the period it was in the room

**Scenario 4: Work-order events not yet available**
- Given the S1 build with no work orders
- When the user opens a roll-up
- Then the screen states that work-order sources are not yet available instead of showing zero

**Scenario 5: Site scope limits the roll-up (negative)**
- Given a user scoped to site 1 and events in site 2 below the same parent
- When the user opens the roll-up
- Then site 2 events are not shown

**Scenario 6: Another organization gets 404**
- Given A location exists in organization A and a user signed in to organization B
- When the user requests /locations/:id/timeline with that id (a read, and a write attempt)
- Then the answer is 404 not found with no hint that the record exists, no write happens, and list, search and export of organization B never include it

## Out of scope here

- Work orders, inspections and parts as sources (S2 and later)
- Dashboards (S5)
- Offline use and native-app behavior (1b); this release is online-only (A12)

## Open questions

- Default tree basis (current) is a lean; confirm with a practitioner [INF]

## Test notes

backend: roll-up query tests with moved nodes. api: timeline level parameter. e2e: toggle the level control.

Every scenario that changes state also expects one audit event in the same unit of work (PLT-22).

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- S1: evidence BrowserAndTimelineTests.AST25_AST03_GivenSystemWithComponents_WhenTimelineRead_ThenOrderedRolledUpFilteredAndSourcesNamed
- S2: evidence BrowserAndTimelineTests.AST25_AST03_GivenSystemWithComponents_WhenTimelineRead_ThenOrderedRolledUpFilteredAndSourcesNamed
- S3: evidence BrowserAndTimelineTests.AST03_S3_S5_GivenAssetMovedOutOfRoom_WhenRoomRollUpRead_ThenBasisDecidesAndSiteScopeLimits
- S4: evidence BrowserAndTimelineTests.AST25_AST03_GivenSystemWithComponents_WhenTimelineRead_ThenOrderedRolledUpFilteredAndSourcesNamed
- S5: evidence BrowserAndTimelineTests.AST03_S3_S5_GivenAssetMovedOutOfRoom_WhenRoomRollUpRead_ThenBasisDecidesAndSiteScopeLimits
- S6: evidence AssetIsolationTests.PLT09_AC1_GivenOrgBRecords_WhenOrgAReadsOrWritesByIdThroughApi_Then404IdenticalAndNothingWritten
