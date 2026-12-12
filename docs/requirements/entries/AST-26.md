---
id: AST-26
title: "Access by site and role; restricted editing for selected assets"
module: "Assets and Locations (AST)"
priority: Should
phase: "1a-S"
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-C-assets-and-locations.md"
decisions: ["A11"]
owner-overlap: "PLT-16 owns permissions; AST-26 maps them to assets (Module H)"
screens: ["scr-ast-asset-detail", "ref-ast-edit-restrictions"]
components: []
---

# AST-26 - Access by site and role; restricted editing for selected assets

## Requirement

Access by site and role; selected assets (for example safety systems) editable only by named roles

Priority and source tags in the BR file: Should; SME:WF. Open-question column: Module H.

## SME lens notes

Tags: [V] read in the named file, [SME] AI persona judgment, [INF] inferred, [U] unverified. Personas are AI lenses, not experts; nothing here is legal or compliance sign-off.

- Walter Fontaine [SME]: selected safety systems editable only by named roles (source column SME:WF in the BR file) [V BR file]

## Acceptance

**Scenario 1: Site scope on lists**
- Given a user assigned to site 1
- When they list assets
- Then only site 1 assets appear; a user with no scope sees nothing

**Scenario 2: Restricted asset is read-only to others**
- Given an asset restricted to a named role
- When a planner without it opens the asset
- Then data is visible but Save, Retire and Change status are unavailable with the reason stated

**Scenario 3: The API enforces it (negative)**
- Given the same asset
- When the planner calls the update API
- Then 403 is returned, no change is made, and the denied attempt is logged

**Scenario 4: Named role can edit**
- Given a user holding the named role
- When they save a change
- Then the change succeeds and is audited

**Scenario 5: Adding a site does not widen a named-list scope (edge)**
- Given a user scoped to a named list of sites
- When a new site is created
- Then the user does not gain access to it

**Scenario 6: Another organization gets 404**
- Given A restricted asset exists in organization A and a user signed in to organization B
- When the user requests /assets/:id with that id (a read, and a write attempt)
- Then the answer is 404 not found with no hint that the record exists, no write happens, and list, search and export of organization B never include it

## Out of scope here

- Role design itself (PLT-16)
- Offline use and native-app behavior (1b); this release is online-only (A12)

## Open questions

- Restriction granularity: per asset with a class default (lean) or per class only? [INF]

## Test notes

backend: policy tests. api: 403 matrix. e2e: restricted asset.

Every scenario that changes state also expects one audit event in the same unit of work (PLT-22).

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- S1: evidence BrowserAndTimelineTests.AST26_S1_S5_GivenSiteScopedPlanner_WhenListingReadingAndCreating_ThenLimitedToScope
- S2: evidence AssetLifecycleTests.AST26_GivenRestrictedAsset_WhenPlannerAndNamedRoleEdit_ThenPlannerRefusedAndNamedRoleSucceeds
- S3: evidence AssetLifecycleTests.AST26_GivenRestrictedAsset_WhenPlannerAndNamedRoleEdit_ThenPlannerRefusedAndNamedRoleSucceeds
- S4: evidence AssetLifecycleTests.AST26_GivenRestrictedAsset_WhenPlannerAndNamedRoleEdit_ThenPlannerRefusedAndNamedRoleSucceeds
- S5: evidence BrowserAndTimelineTests.AST26_S1_S5_GivenSiteScopedPlanner_WhenListingReadingAndCreating_ThenLimitedToScope
- S6: evidence AssetIsolationTests.AST26_S6_GivenRestrictedAssetOfB_WhenOrgAReadsOrWrites_Then404AndNothingWritten
