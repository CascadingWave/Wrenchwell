---
id: AST-07
title: "Catch-all assets only by an admin, reported as data-quality"
module: "Assets and Locations (AST)"
priority: Should
phase: "1a-S"
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-C-assets-and-locations.md"
decisions: ["A5", "A7"]
owner-overlap: "AST-07 supplies signals; RPT-18 owns the data-quality view"
screens: ["scr-ast-asset-add", "scr-ast-dq-list"]
components: []
---

# AST-07 - Catch-all assets only by an admin, reported as data-quality

## Requirement

Creating a generic catch-all asset is allowed only by an admin and is reported as a data-quality item

Priority and source tags in the BR file: Should; RES 8; SME:AR. Open-question column: none.

## SME lens notes

Tags: [V] read in the named file, [SME] AI persona judgment, [INF] inferred, [U] unverified. Personas are AI lenses, not experts; nothing here is legal or compliance sign-off.

- Anil Raman [SME]: a 'Misc Equipment' catch-all created by a non-admin or by CSV is a top data-quality scenario (Consult_Anil_Raman s8) [V]
- Rosalie Thibodeaux [SME]: technicians still need a minimal quick create, flagged needs completion, which is not a catch-all (Consult_Rosalie_Thibodeaux s7) [V]

## Acceptance

**Scenario 1: Admin creates a catch-all**
- Given an organization administrator
- When the administrator uses Create catch-all asset
- Then the asset is saved, a data-quality item of kind catch-all is created, and an audit event is written

**Scenario 2: Non-admin cannot (negative)**
- Given a planner or technician
- When they open Add asset
- Then Create catch-all asset is not offered, and an API attempt is refused with 403 and the denied attempt is logged

**Scenario 3: CSV cannot create one for a non-admin (edge)**
- Given a CSV row marked as catch-all, imported by a non-admin
- When the dry run executes
- Then the row errors with a reason and nothing is written

**Scenario 4: Technician quick create is not a catch-all**
- Given a technician
- When they quick-create with name, location and photo
- Then the asset is saved flagged needs completion, not as a catch-all

**Scenario 5: Another organization gets 404**
- Given A catch-all asset exists in organization A and a user signed in to organization B
- When the user requests /assets/:id with that id (a read, and a write attempt)
- Then the answer is 404 not found with no hint that the record exists, no write happens, and list, search and export of organization B never include it

## Out of scope here

- Reporting on catch-all counts (S5)
- Offline use and native-app behavior (1b); this release is online-only (A12)

## Open questions

- What marks an asset as a catch-all: an explicit action plus a class flag? Lean yes [INF]

## Test notes

backend: guard. api: 403 test. e2e: administrator versus planner on the add screen.

Every scenario that changes state also expects one audit event in the same unit of work (PLT-22).

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- S1: evidence AssetRecordTests.AST07_GivenRoles_WhenCreatingCatchAllAndQuickCreate_ThenAdminOnlyAndTechnicianFlagged
- S2: evidence AssetRecordTests.AST07_GivenRoles_WhenCreatingCatchAllAndQuickCreate_ThenAdminOnlyAndTechnicianFlagged
- S3: evidence ImportTests.AST07_S3_GivenPlannerAndCatchAllRow_WhenDryRunAndCommit_ThenRowErrorsAndNothingWritten
- S4: evidence AssetRecordTests.AST07_GivenRoles_WhenCreatingCatchAllAndQuickCreate_ThenAdminOnlyAndTechnicianFlagged
- S5: evidence AssetIsolationTests.PLT09_AC1_GivenOrgBRecords_WhenOrgAReadsOrWritesByIdThroughApi_Then404IdenticalAndNothingWritten
