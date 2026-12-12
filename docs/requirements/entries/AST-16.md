---
id: AST-16
title: "Retire, never delete"
module: "Assets and Locations (AST)"
priority: Must
phase: "1a"
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-C-assets-and-locations.md"
decisions: ["A5", "A8", "D10", "D10a"]
owner-overlap: "AST-16 owns retire; PLT-23 owns retention (WOM-49 holds defaults)"
screens: ["scr-ast-asset-list", "scr-ast-asset-detail"]
components: []
---

# AST-16 - Retire, never delete

## Requirement

**Retire; never delete.** Retiring suspends PMs and keeps all records for their retention periods (WOM-49)

Priority and source tags in the BR file: Must; SME:AR, WF; D10. Open-question column: none.

Cross-reference WOM-49 (verbatim, first sentences): **Retention setting per record type** with legal hold. No user delete action on records inside their retention period. Default after retention expires is keep; purge only by an explicit customer policy (D10, D10a).

## SME lens notes

Tags: [V] read in the named file, [SME] AI persona judgment, [INF] inferred, [U] unverified. Personas are AI lenses, not experts; nothing here is legal or compliance sign-off.

- Walter Fontaine [SME]: retire-never-delete and keep-by-default (D10, D10a); no user delete inside retention (Consult_Walter_Fontaine s2) [V]
- Anil Raman [SME]: retiring a parent with active children is blocked; the tag is released only on retire (Consult_Anil_Raman s5) [V]

## Acceptance

**Scenario 1: Retire records date, reason and user**
- Given an in-service asset
- When an administrator retires it with a reason
- Then status is retired, date, reason and user are recorded, one audit event is written, and PMs for it are suspended

**Scenario 2: No delete anywhere (negative)**
- Given a retired asset
- When a user searches the UI and calls DELETE on the API
- Then no delete control exists, the API has no delete route for assets, and a database delete is blocked

**Scenario 3: Records stay**
- Given a retired asset with history, documents and meters
- When a user opens and exports it
- Then everything is readable and exportable and is held for its retention period

**Scenario 4: Active children block retire (edge)**
- Given a parent asset with an active child
- When the parent is retired
- Then the retire is refused unless the child is retired or re-parented in the same action

**Scenario 5: Reactivate**
- Given a retired asset
- When an administrator reactivates it with a reason
- Then status returns to in service, the event is audited, and the tag is re-checked for uniqueness

**Scenario 6: Another organization gets 404**
- Given A retired asset exists in organization A and a user signed in to organization B
- When the user requests /assets/:id with that id (a read, and a write attempt)
- Then the answer is 404 not found with no hint that the record exists, no write happens, and list, search and export of organization B never include it

## Out of scope here

- PM generation suspension logic in S3 (S1 sets the status)
- Purge (needs a customer policy, PLT-23)
- Offline use and native-app behavior (1b); this release is online-only (A12)

## Open questions

- None

## Test notes

backend: retire guard and database delete block. api: retire and reactivate. e2e: retire flow.

Every scenario that changes state also expects one audit event in the same unit of work (PLT-22).

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- S1: evidence AssetLifecycleTests.AST16_GivenParentWithActiveChild_WhenRetiring_ThenBlockedUnlessChildrenRetire_AndNeverDeleted
- S2: evidence AssetLifecycleTests.AST16_GivenParentWithActiveChild_WhenRetiring_ThenBlockedUnlessChildrenRetire_AndNeverDeleted
- S3: evidence AssetSectionTests.AST16_S3_GivenRetiredAssetWithHistoryAndDocuments_WhenOpenedAndExported_ThenEverythingReadableAndExportable
- S4: evidence AssetLifecycleTests.AST16_GivenParentWithActiveChild_WhenRetiring_ThenBlockedUnlessChildrenRetire_AndNeverDeleted
- S5: evidence AssetLifecycleTests.AST16_S5_GivenRetiredAsset_WhenAdministratorReactivatesWithReason_ThenInServiceAuditedAndTagRechecked
- S6: evidence AssetIsolationTests.AST16_S6_GivenRetiredAssetOfB_WhenOrgAReadsOrReactivates_Then404AndStillRetired
