---
id: AST-11
title: "Safety-critical flag independent of criticality"
module: "Assets and Locations (AST)"
priority: Should
phase: "1a-S"
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-C-assets-and-locations.md"
decisions: ["DC2"]
owner-overlap: "AST-11 owns the flag"
screens: ["scr-ast-asset-add", "scr-ast-asset-detail"]
components: []
---

# AST-11 - Safety-critical flag independent of criticality

## Requirement

A separate **safety-critical** flag, independent of criticality

Priority and source tags in the BR file: Should; SME:WF. Open-question column: DC2.

## SME lens notes

Tags: [V] read in the named file, [SME] AI persona judgment, [INF] inferred, [U] unverified. Personas are AI lenses, not experts; nothing here is legal or compliance sign-off.

- Walter Fontaine [SME]: the flag is separate from criticality (source column SME:WF in the BR file) [V BR file]

## Acceptance

**Scenario 1: Flag independent of criticality**
- Given an asset with criticality C
- When an administrator sets safety-critical
- Then the flag is saved and the criticality stays C

**Scenario 2: Flag change is audited**
- Given a flagged asset
- When a user clears the flag
- Then an audit event records old and new value, who and when

**Scenario 3: Filter by flag**
- Given flagged and unflagged assets
- When the user filters the browser by safety-critical
- Then only flagged assets are listed

**Scenario 4: Restricted editing may apply (edge)**
- Given an asset with restricted editing (AST-26)
- When a user without the named role tries to clear the flag
- Then the change is refused with the reason stated

**Scenario 5: Another organization gets 404**
- Given A flagged asset exists in organization A and a user signed in to organization B
- When the user requests /assets/:id with that id (a read, and a write attempt)
- Then the answer is 404 not found with no hint that the record exists, no write happens, and list, search and export of organization B never include it

## Out of scope here

- Behavior triggered by the flag in work orders (S2)
- Offline use and native-app behavior (1b); this release is online-only (A12)

## Open questions

- Who may set the flag by default: edit permission on the asset (lean) or administrators only? [INF]

## Test notes

backend: flag audit. api: filter. e2e: set and filter.

Every scenario that changes state also expects one audit event in the same unit of work (PLT-22).

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- S1: evidence AssetRecordTests.AST11_AST18_GivenAsset_WhenFlagAndCommercialValuesChange_ThenIndependentAuditedAndValidated
- S2: evidence AssetRecordTests.AST11_AST18_GivenAsset_WhenFlagAndCommercialValuesChange_ThenIndependentAuditedAndValidated
- S3: evidence AssetRecordTests.AST11_AST18_GivenAsset_WhenFlagAndCommercialValuesChange_ThenIndependentAuditedAndValidated
- S4: evidence AssetLifecycleTests.AST26_GivenRestrictedAsset_WhenPlannerAndNamedRoleEdit_ThenPlannerRefusedAndNamedRoleSucceeds
- S5: evidence AssetIsolationTests.AST11_S5_GivenSafetyCriticalAssetOfB_WhenOrgAReadsOrWrites_Then404AndFlagUnchanged
