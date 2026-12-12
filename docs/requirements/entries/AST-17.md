---
id: AST-17
title: "Transfer with approval, reason and history"
module: "Assets and Locations (AST)"
priority: Should
phase: "1a-S"
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-C-assets-and-locations.md"
decisions: ["A5", "A23"]
owner-overlap: "AST-17 owns transfer"
screens: ["scr-ast-transfer-list", "scr-ast-transfer-add", "scr-ast-transfer-detail"]
components: []
---

# AST-17 - Transfer with approval, reason and history

## Requirement

**Transfer** an asset between locations or sites with an approval step, reason and history, including rotating spares

Priority and source tags in the BR file: Should; CMP 3/4 (Fiix, MaintainX, Limble); SME:MD. Open-question column: none.

## SME lens notes

Tags: [V] read in the named file, [SME] AI persona judgment, [INF] inferred, [U] unverified. Personas are AI lenses, not experts; nothing here is legal or compliance sign-off.

- Anil Raman [SME]: history keeps the location at the time; children follow is an explicit choice (Consult_Anil_Raman s3) [V]

## Acceptance

**Scenario 1: Request does not move the asset**
- Given an asset in room 1
- When a planner requests a transfer to room 2 with a reason
- Then the request is created as requested and the asset's location is unchanged

**Scenario 2: Requester cannot approve (negative)**
- Given a requested transfer
- When the requester opens it
- Then Approve is unavailable and an API approve returns 403

**Scenario 3: Complete after approval**
- Given an approved transfer
- When a supervisor completes it
- Then the location changes on completion and not before, children follow when chosen, history keeps the location at the time, and audit events are written

**Scenario 4: Cross-site needs both sites (edge)**
- Given a transfer across sites
- When a requester with permission on only one site requests it
- Then the request is refused with the reason stated

**Scenario 5: Completed transfers are not edited**
- Given a completed transfer
- When a user tries to edit it
- Then editing is unavailable; a correction is a further transfer

**Scenario 6: Another organization gets 404**
- Given A transfer exists in organization A and a user signed in to organization B
- When the user requests /assets/transfers/:id with that id (a read, and a write attempt)
- Then the answer is 404 not found with no hint that the record exists, no write happens, and list, search and export of organization B never include it

## Out of scope here

- Rotating-spares logistics beyond a location change
- Offline use and native-app behavior (1b); this release is online-only (A12)

## Open questions

- Does a rejection need a reason? Lean yes [INF]

## Test notes

backend: state machine. api: transitions. e2e: request, approve, complete.

Every scenario that changes state also expects one audit event in the same unit of work (PLT-22).

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- S1: evidence TransferTests.AST17_GivenRequest_WhenApprovedByAnotherAndCompleted_ThenMovesWithChildrenAndFreezes
- S2: evidence TransferTests.AST17_GivenRequest_WhenApprovedByAnotherAndCompleted_ThenMovesWithChildrenAndFreezes
- S3: evidence TransferTests.AST17_GivenRequest_WhenApprovedByAnotherAndCompleted_ThenMovesWithChildrenAndFreezes
- S4: evidence TransferTests.AST17_S4_GivenRequesterWithOneSite_WhenCrossSiteRequested_ThenRefusedWithReason
- S5: evidence TransferTests.AST17_GivenRequest_WhenApprovedByAnotherAndCompleted_ThenMovesWithChildrenAndFreezes
- S6: evidence AssetIsolationTests.PLT09_AC1_GivenOrgBRecords_WhenOrgAReadsOrWritesByIdThroughApi_Then404IdenticalAndNothingWritten
