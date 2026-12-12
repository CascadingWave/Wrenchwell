---
id: AST-25
title: "Asset timeline"
module: "Assets and Locations (AST)"
priority: Must
phase: "1a"
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-C-assets-and-locations.md"
decisions: ["A15", "A23"]
owner-overlap: "AST-25 owns the timeline; later modules register sources (ITimelineSource)"
screens: ["scr-ast-location-detail", "scr-ast-timeline", "scr-ast-transfer-detail"]
components: []
---

# AST-25 - Asset timeline

## Requirement

One **asset timeline** shows work orders, inspections, readings, downtime, parts used, status changes, documents and certifications

Priority and source tags in the BR file: Must; CMP 4/4 (asset history); SME:all. Open-question column: none.

## SME lens notes

Tags: [V] read in the named file, [SME] AI persona judgment, [INF] inferred, [U] unverified. Personas are AI lenses, not experts; nothing here is legal or compliance sign-off.

- Anil Raman [SME]: the timeline is a query, not a table; each source returns event_type, occurred_at, recorded_at, actor, summary, detail_ref and location_id_at_time; ordered by occurred_at, ties by recorded_at (Consult_Anil_Raman s7) [V]

## Acceptance

**Scenario 1: S1 sources shown**
- Given an asset with status changes, a transfer, meter readings and a document
- When a user opens the timeline
- Then events appear in order with who and a summary, and readings are collapsed to daily aggregates

**Scenario 2: Unavailable sources are stated (edge)**
- Given the S1 build without work orders
- When the timeline opens
- Then the screen lists source types not yet available instead of implying no events

**Scenario 3: Filter**
- Given a timeline
- When a user filters by event type and date range
- Then only matching events show

**Scenario 4: Site scope (negative)**
- Given events outside a user's site scope
- When the user opens the timeline
- Then those events are not shown

**Scenario 5: Timeline events cannot be edited (negative)**
- Given an event
- When a user looks for edit or delete
- Then none exists; events are append-only

**Scenario 6: Another organization gets 404**
- Given An asset timeline exists in organization A and a user signed in to organization B
- When the user requests /assets/:id/timeline with that id (a read, and a write attempt)
- Then the answer is 404 not found with no hint that the record exists, no write happens, and list, search and export of organization B never include it

## Out of scope here

- Work orders, inspections, parts and certifications as sources (S2 and later)
- Offline use and native-app behavior (1b); this release is online-only (A12)

## Open questions

- None

## Test notes

backend: source registry and ordering. api: timeline query. e2e: open the timeline.

Every scenario that changes state also expects one audit event in the same unit of work (PLT-22).

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- S1: evidence BrowserAndTimelineTests.AST25_AST03_GivenSystemWithComponents_WhenTimelineRead_ThenOrderedRolledUpFilteredAndSourcesNamed
- S2: evidence AssetRulesTests.AST25_S2_GivenPlannedSources_ThenWorkOrdersAndInspectionsArePlanned; BrowserAndTimelineTests.AST25_AST03_GivenSystemWithComponents_WhenTimelineRead_ThenOrderedRolledUpFilteredAndSourcesNamed
- S3: evidence BrowserAndTimelineTests.AST25_AST03_GivenSystemWithComponents_WhenTimelineRead_ThenOrderedRolledUpFilteredAndSourcesNamed
- S4: evidence BrowserAndTimelineTests.AST25_AST03_GivenSystemWithComponents_WhenTimelineRead_ThenOrderedRolledUpFilteredAndSourcesNamed
- S5: evidence BrowserAndTimelineTests.AST25_AST03_GivenSystemWithComponents_WhenTimelineRead_ThenOrderedRolledUpFilteredAndSourcesNamed
- S6: evidence AssetIsolationTests.PLT09_AC1_GivenOrgBRecords_WhenOrgAReadsOrWritesByIdThroughApi_Then404IdenticalAndNothingWritten
