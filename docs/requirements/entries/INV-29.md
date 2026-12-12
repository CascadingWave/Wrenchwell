---
id: INV-29
title: "Tool check-out and check-in (built once with AST-30)"
module: "Parts, Inventory and Purchasing (INV)"
priority: Could
phase: run2
slice: R2
status: Closed
closed: "2026-11-02, merged in e3c5722 (Run 2, PR 5)"
source: "Business_Requirements/cmms-business-requirements-D-parts-inventory-purchasing.md"
parent: "AST-30 owns the custody mechanism (PR03 2.5). This entry is built ONCE together with AST-30 (decision D12); it has no code of its own."
decisions: ["D12", "DD5", "PR03 2.5"]
owner-overlap: "AST-30 owns custody; INV-29 refers to it"
screens: ["scr-ast-custody-list", "scr-ast-custody-checkout", "scr-ast-custody-checkin", "scr-ast-asset-detail"]
components: []
---

# INV-29 - Tool check-out and check-in (built once with AST-30)

## Requirement

Verbatim from Module D of the business requirements (priority column: Could; source: CMP 1/4 (Fiix); SME:GH; PR02; PR03 2.5; open question: DD5):

> **Tool check-out and check-in** with due-back date and condition. Uses the custody mechanism owned by AST-30 (PR03 2.5); consumable parts are not custody items

Per decision D12 this is the same feature as AST-30 across two modules: one record type (`app.custody_record`), one set of screens (scr-ast-custody-*), one set of audit events (`assets.custody.checked_out|checked_in|overdue_flagged|due_changed`). Tools are assets in a portable class; no tool table is created. The Gate 5 package states that the feature was built once under AST.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Gwendolyn Hebert (storeroom) [SME]: the storeroom view is the custody list filtered to tools; stock counts of consumables never go through custody [V INV-29 text].
- Anil Raman [SME]: one mechanism avoids two histories of the same wrench [INF].
- Open question DD5 of the source row is not restated in this tree; its answer is [U].

## Acceptance

### INV-29-AC1: Tool check-out records due-back and condition

- **Given** a tool that is an asset in a portable class (for example a torque wrench)
- **When** a storeroom user checks it out through the custody screen with a holder, a due-back date and the condition
- **Then** AST-30-AC1 applies unchanged: one open record, the custody panel on the asset, and `assets.custody.checked_out` audited

### INV-29-AC2: Tool check-in restores availability

- **Given** a checked-out tool
- **When** it is checked in with a condition
- **Then** AST-30-AC3 applies: record closed and frozen, tool available, `assets.custody.checked_in` audited

### INV-29-AC3: Consumable parts are refused (negative)

- **Given** a stocked consumable part (an inventory part, not an asset)
- **When** a user looks for it in check-out
- **Then** it cannot be selected, the screen states "Consumable parts are issued from stock, not checked out", and no custody record can reference a part

### INV-29-AC4: One feature, not two

- **Given** the repository after the run
- **When** custody tables and endpoints are listed
- **Then** exactly one custody table and one set of endpoints exist, and neither the Inventory module nor any tool table duplicates them

## Out of scope here

Not in scope / deferred (all of AST-30's deferrals apply) [V Addendum D12]: badge QR plus PIN (PLT-53), out-of-calibration block, lock or tag custody, consumables.

## Open questions

- DD5 (source row): answer not carried in the files read; Developer notes if it affects the tool class list.

## Test notes

Tests are those of AST-30; INV-29-AC3 and AC4 add a negative test for parts and a structural check on tables.

## Closure (Run 2, Round E)

Resolved by the Developer at task complete with AST-30 (built once; the Orchestrator closes after merge). Code: commit f42065a on feature/20261101-wrenchwell-run2. Disposition: resolved, verified by the AST-30 tests.

- AC1 and AC2: the AST-30 tests apply unchanged (tools are assets of a portable class); the custody list has a Tools view (`/assets/custody?tools=1`, toolsOnly).
- AC3: the check-out screen takes an asset only and states "Consumable parts are issued from stock, not checked out." (frontend custody-checkout.spec.ts INV29_AC3, written red first); `app.custody_record` references `app.asset` only.
- AC4: structural Run2RoundETests INV29_AC4: exactly one custody table (M028), no tool table, the only item key is to `app.asset`, one custody endpoints file.
