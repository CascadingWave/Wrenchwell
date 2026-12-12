---
id: AST-12
title: "Optional pack flags on an asset"
module: "Assets and Locations (AST)"
priority: Should
phase: "1a-S"
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-C-assets-and-locations.md"
decisions: ["A9", "PLT-37"]
owner-overlap: "Pack flag definitions are pack data owned by Platform (PLT-12, PLT-37)"
screens: ["ref-plt-pack-content", "scr-ast-asset-detail"]
components: []
---

# AST-12 - Optional pack flags on an asset

## Requirement

Optional **pack flags** on an asset: process-critical equipment, life-safety equipment, food-contact equipment, lockout required, permit required, authorized-repair only

Priority and source tags in the BR file: Should; REG 1910.119(j)(1), 482.41, 117.40, 1910.147, 1910.178(q)(1); SME:WF. Open-question column: Content by pack in Module F.

## SME lens notes

Tags: [V] read in the named file, [SME] AI persona judgment, [INF] inferred, [U] unverified. Personas are AI lenses, not experts; nothing here is legal or compliance sign-off.

- Walter Fontaine [SME]: the flags are process-critical, life-safety, food-contact, lockout required, permit required, authorized-repair only; the BR source column cites REG 1910.119(j)(1), 482.41, 117.40, 1910.147, 1910.178(q)(1) [V BR file]. Whether any rule applies to a customer is a question for that customer's counsel; no sign-off is given here.

## Acceptance

**Scenario 1: Flag available when the pack is on**
- Given the Safety pack on for the organization
- When a user opens the Flags tab
- Then the pack flags are offered

**Scenario 2: Set and clear is audited**
- Given a pack flag is offered
- When a user sets, then clears the flag
- Then two audit events record old and new values

**Scenario 3: Pack off hides but retains (edge)**
- Given an asset with a pack flag set, then the pack switched off
- When a user opens the asset
- Then the flag is hidden and its value is retained, and it shows again when the pack is switched on

**Scenario 4: Unknown flag code rejected (negative)**
- Given an API client
- When it posts a flag code that no pack registers
- Then the request is refused with 422 and nothing is stored

**Scenario 5: Another organization gets 404**
- Given An asset's flags exists in organization A and a user signed in to organization B
- When the user requests /assets/:id with that id (a read, and a write attempt)
- Then the answer is 404 not found with no hint that the record exists, no write happens, and list, search and export of organization B never include it

## Out of scope here

- Flag content by pack (Module F, later runs)
- Behaviors such as lockout enforcement (S2)
- Offline use and native-app behavior (1b); this release is online-only (A12)

## Open questions

- Module F defines flag content; S1 builds the mechanism only

## Test notes

backend: registered flag codes. api: set and clear. e2e: Flags tab.

Every scenario that changes state also expects one audit event in the same unit of work (PLT-22).

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- S1: evidence AssetLifecycleTests.AST12_GivenSafetyPack_WhenFlagsSetClearedAndPackSwitched_ThenOfferedAuditedHiddenAndRetained
- S2: evidence AssetLifecycleTests.AST12_GivenSafetyPack_WhenFlagsSetClearedAndPackSwitched_ThenOfferedAuditedHiddenAndRetained
- S3: evidence AssetLifecycleTests.AST12_GivenSafetyPack_WhenFlagsSetClearedAndPackSwitched_ThenOfferedAuditedHiddenAndRetained
- S4: evidence AssetLifecycleTests.AST12_GivenSafetyPack_WhenFlagsSetClearedAndPackSwitched_ThenOfferedAuditedHiddenAndRetained
- S5: evidence AssetIsolationTests.PLT09_AC1_GivenOrgBRecords_WhenOrgAReadsOrWritesByIdThroughApi_Then404IdenticalAndNothingWritten

## Run 9 amendment

AM-14 (Run 9 round R4, Addendum D25, D18): priority Should (Must when the matching pack is switched on, PEN-39). The front-matter priority stays Should; the condition is carried here and in the AST-12 row of the module C file and the phase assignment. The row also says "Protected like AST-11: AI and imports never change a pack flag (PR03 7.9, AST-08)"; the person-only guard is built by PEN-39. The earlier text above stays; this entry stays Closed. Recorded in docs/requirements/run9-amendment-log.md.
