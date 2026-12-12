---
id: L-R3
title: "Retiring a parent asset or completing a transfer must not reach child assets the caller cannot edit"
module: "Assets and Locations (AST)"
priority: Should
phase: run2
slice: R2
status: Closed
closed: "2026-11-02, merged in e3c5722 (Run 2, PR 5)"
source: "Gate5_Report_Run1 lead R3 (review item C4); Runs/Run2/work/leads.md section 1; Architecture Addendum v1 D13"
parent: "AST-16 (Retire, never delete) and AST-17 (Transfer with approval, reason and history), closed in Run 1"
decisions: ["D13", "A22"]
owner-overlap: "AST-26 owns access by site and restricted editing; AST-16 and AST-17 own the actions"
screens: ["scr-wiz-asset-retire", "scr-ast-transfer-detail"]
components: []
---

# L-R3 - Child assets and site permissions in retire and transfer

## Requirement

Defect lead: retire (modes "retire" and "detach") and transfer completion with "children follow" change child assets without checking that the caller may edit each child at the child's own site; mode "detach" checks nothing; a failure part-way leaves earlier children already saved [V leads.md section 1]. Decision D13: before anything changes, pre-check ALL children for Assets.Edit at their site plus the edit restriction; refuse the whole action with 403. Applies to retire, transfer request and transfer complete. Local helper in AssetService; the shared EnsureEditableAsync is not changed. Visible behaviour change (users who succeeded across sites now get 403): listed for Scott.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Anil Raman [SME]: a half-moved tree is worse than a refusal; the action is all or nothing [INF].
- Priya Nair [SME]: the refusal must not disclose the name or site of a child the caller cannot see [V leads.md section 1].
- Marcus Delacroix [SME]: site-limited planners should be told which action they lack, in plain words [INF].

## Acceptance

### L-R3-AC1: Retire with a child at a site the caller cannot edit is refused whole

- **Given** a planner with Assets.Edit at site A only, a parent at site A and a child at site B
- **When** the planner retires the parent in mode "retire", and again in mode "detach"
- **Then** each answers 403 "Child assets at a site you cannot change", the parent and child are unchanged, and no audit event is written

### L-R3-AC2: Edit restriction on a child is honoured in detach mode

- **Given** a child under an edit restriction the caller does not hold
- **When** the parent is retired in mode "detach"
- **Then** the action is refused with 403 and nothing changes (today it passes)

### L-R3-AC3: Transfer request and completion check children

- **Given** a transfer with "children follow" whose child sits at a site the caller cannot edit
- **When** the transfer is requested, and when it is completed
- **Then** both are refused with 403 before any change, no completed transfer row is written for the child, and the requester learns at request time

### L-R3-AC4: Positive control and no partial effect

- **Given** a caller with Assets.Edit on every involved site, and a tree where the third of three children would be refused
- **When** the caller retires the parent in the first case, and a caller lacking the third child's site tries in the second
- **Then** the first succeeds for all children; the second changes none of the three

## Out of scope here

Not in scope / deferred: changing the shared EnsureEditableAsync, AssetTree, GrantCeiling; who may complete a transfer (UX1 question 9 stays open for Scott). Block mode and block-on-live-children are unchanged [V leads.md section 1].

## Open questions

- Permission choice for completing "children follow": D13 fixes Assets.Edit at each child's site; leads.md suggested Transfers.Approve at the child site as the stricter alternative. Developer records the final choice.

## Test notes

api and backend: red-first tests for each path; the Assets integration tests that retire or transfer across sites must use an all-sites administrator. Isolation suite untouched.

## Closure (Run 2, Round B)

Resolved by the Developer at task complete (the Orchestrator closes after merge). Code: commits 609914f, 682e988, 6d0a629 on feature/20261101-wrenchwell-run2. Tests were written first by the QA Engineer and shown red before the change. Disposition: resolved, verified by automated tests and the Round B E2E on the Developer stack.

- AC1: integration ChildSiteScopeTests.LR3_AC1_GivenS1OnlyPlannerAndChildAtS2_WhenRetiringParent_Then403AndNothingChanges (retire and detach) and LR3_AC1_GivenRefusedChild_WhenRetiring_ThenRefusalDoesNotNameChildOrSite (red before: 200).
- AC2: LR3_AC2_GivenEditRestrictionOnChildNotHeld_WhenRetiringParentInDetachMode_Then403AndNothingChanges (red before: 200).
- AC3: LR3_AC3_GivenS1OnlyPlanner_WhenRequestingChildrenFollowTransfer_Then403AndNoTransferRow and LR3_AC3_GivenApprovedChildrenFollowTransfer_WhenS1OnlySupervisorCompletes_Then403AndChildNotMoved. Permission chosen for completing with children following: Assets.Edit at each child site plus its edit restriction (D13 text; decision register R2-10).
- AC4: LR3_AC4_GivenAllSitesAdministrator_WhenRetiringParentWithChildrenAtTwoSites_Then200AndAllRetired (positive control) and LR3_AC4_GivenPlannerWithoutThirdChildSite_WhenRetiringParent_Then403AndNoChildChanged. AssetLifecycleTests and TransferTests unchanged and green. Helper AssetService.EnsureChildrenEditableAsync; EnsureEditableAsync unchanged.
