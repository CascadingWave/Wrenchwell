---
id: INV-14
title: "Costing method as an organization setting (average default, FIFO selectable) with a recorded cut-over"
module: "Parts, inventory and purchasing (INV)"
priority: Should
phase: run16
slice: "A"
round: "R1"
status: Resolved
source: "Business requirements D INV-14, DD2; Run 16 scope A; grounding G1 findings 2, 3"
tag: PARTIAL
decisions: ["DD2", "RS1", "RS3", "RS4", "SA4"]
owner-overlap: "INV-14a (layers and issue cost), INV-14b (closed order and INV-24 consistency), INV-14c (valuation and screens), INV-12 (negative stock setting shares the draft and approve flow)"
screens: ["parts/stock/ledger (settings card)"]
components: ["InventorySettingsService (extended)", "rule set inventory.stock key costing_method", "app.costing_cutover (M285)", "GET /inventory/costing/cutovers", "event inventory.costing.cutover"]
---

# INV-14 - Costing method setting and cut-over

## Requirement

Average cost is the default; FIFO is selectable as a setting (DD2). Scope RS1: per organization. The change is drafted by one inventory administrator and approved by a different one (existing flow). Approval records one cut-over; nothing posted changes (RS3). Cost is still taken at issue and posted to the work order; no accounting entries.

## Grounding

Cost is organization-wide per part (`M059_InventoryCore.sql:483-505`; `StockLedger.cs:119-187`). Setting flow: `InventoryAdmin.cs:100-205`, routes `InventoryEndpoints.cs:106-110`. `ApproveAsync` keeps the draft date as EffectiveFrom (`:136, :173`), so the cut-over table, not the rule date, is the truth (SA4).

## Design

`PUT /inventory/settings` gains `costingMethod` (`average`|`fifo`, 422 `costing_method_invalid`). Approval by a different administrator inserts `app.costing_cutover` (previous, new, DB-clock effective_at, approver, draft id, reason) in the same transaction and writes `inventory.costing.cutover`; an unchanged method writes no cut-over. `GET /inventory/settings` returns `costingMethod`, `costingSince`, pending draft method; `GET /inventory/costing/cutovers` lists history. Spec sections 3.1, 4.1, 4.2, 5, 6.

## Acceptance

### INV-14-AC1: draft, second-person approval, cut-over recorded
- **Given** organization Alpha (synthetic) on average cost, administrators Ana and Ben (both `inventory.administer` on all sites)
- **When** Ana drafts costing method FIFO with reason "Move to FIFO for the new fiscal year", then Ana tries to approve, then Ben approves
- **Then** Ana's approval is refused (existing "another administrator must approve" message), Ben's succeeds, exactly one `costing_cutover` row exists (previous average, method fifo, approver Ben, effective_at from the database clock), `inventory.settings.approved` and `inventory.costing.cutover` are audited in the same transaction, and `GET /inventory/settings` shows FIFO since that moment

### INV-14-AC2: invalid, unchanged and stale drafts
- **Given** Alpha on FIFO and a pending draft by Ana
- **When** a draft with method "lifo" is sent, then a draft with method fifo (unchanged) is approved, then Ana's first draft is approved after a newer draft replaced it
- **Then** "lifo" is 422 `costing_method_invalid` and nothing is stored, the unchanged-method approval writes no cut-over row (only the settings audit row), and the replaced draft is 409 `draft_not_pending`

### INV-14-AC3: tenant isolation and not retroactive
- **Given** organization Beta (synthetic) with its own average-cost settings and ledger, and a draft in Alpha approved three days after it was written
- **When** Alpha's draft is approved and Beta reads `/inventory/costing/cutovers` and `/inventory/settings`
- **Then** Beta sees no Alpha cut-over and stays on average, Alpha's cut-over `effective_at` is the approval time (not the draft date), ledger rows posted before it are not read-modified (row count and content hash unchanged), and two approvers racing one draft give exactly one cut-over (the second is 409 `draft_not_pending`)

## Resolution (Run 16 R1, Developer, 2026-12-04)
- Evidence (commits on feature/20261204-wrenchwell-run16): red tests 45347d65 (QA Engineer subagent, before the code; schema M284-M288 by the Database Engineer subagent); code 094f5a94, fixes 449e0b29 (F1827-F1830), 6a855174; release record M284-M288 listed at 7fe28d5d (F1837). Forks F1800-F1807, F1818-F1831 in docs/requirements/run16-decision-register.md.
- Red at 45347d65 (no R1 product code): unit 14 failed of 14, structural 2 failed of 70, integration 58 failed of 59.
- Green: unit Run16FifoMath 14/14 and full unit 3333/3334 (the 1 is an R2 test, fixed F1836); structural R1 shard 70/70; integration Run16 59/59; siblings Run4 inventory 29/29, Run12 stock 9/9, Run5 596/596, Run6 523/523, Run7 444/444, Run8 420/420, Run9 1243/1243; frontend build green (initial 580.12 kB, budget 600 kB); frontend parts-r16.spec 8/8.
- Disposition: resolved, not yet live-verified (the desktop E2E run16-r1-fifo and the walkthrough D1-D7 run with the R2 E2E on the live stack).
