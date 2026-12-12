---
id: INV-11
title: "Stock transactions (append-only ledger)"
module: "Parts, inventory and purchasing (INV)"
priority: Must
phase: run5
slice: S4
status: Closed
resolved: 2026-11-08
source: "Runs/Run5/work/grounding_B.md section 1 row INV-11, ambiguity A6 and global constraints (PEN-08, PEN-18, PLT-22); grounding_A.md sections 2.1, 2.2, 2.4; docs/requirements/modules/cmms-business-requirements-D-parts-inventory-purchasing.md (INV-11); Addendum Run 5 D5, D6, D11, D24, D25, D29"
parent: "INV-11 (Module D). Round R1. Evidence SME:GH, WF, AR; D10; PR03 7.5, 7.9."
decisions: ["Addendum D3", "Addendum D5", "Addendum D6", "Addendum D23", "Addendum D24", "Addendum D25", "Addendum D26", "Addendum D29", "PEN-08", "PEN-18", "PLT-22", "RS1", "RS5", "RS8"]
owner-overlap: "INV-10 quantities (derived from this ledger), INV-12 negative stock, INV-15 issue and return from the work order (R2), INV-13 transfers (R2), INV-24 receiving (R3), INV-28 counts (R4), INV-33 stock import posts opening rows (R4), WOM-21 part lines, WOM-18 cost roll-up"
screens: ["scr-stk-ledger", "scr-stk-adjust"]
components: ["movement history table with filters", "receive / adjust / scrap / reverse dialog", "IStockService (Inventory.Contracts)", "ledger append service with balance row lock"]
---

# INV-11 - Stock transactions

## Requirement

Full source text: "Quantity changes only through **transactions**: receive, reserve, issue, return, scrap, adjust, transfer, count. Each records who, when, work order and asset; adjustments need a reason; no direct quantity edit. Every write records the actor type (human, import, API, rule, AI) (PR03 7.5). **AI never changes a stock figure** (PR03 7.9)."

Screens: scr-stk-ledger (movement history with filters by part, bin, kind, work order, actor, date; the negative-stock override report tab belongs to INV-12), scr-stk-adjust (dialog: receive, adjust, scrap, reverse, with reason, bin, quantity in base or a defined unit). Permission area: inventory (view to read; receive, issue, adjust, transfer each its own verb; adjust is sensitive; a reversal needs inventory.adjust; import for opening rows).

REUSE (confirmed paths, grounding_A): `IAuditWriter` in the same unit of work (`backend/src/Wrenchwell.Modules.Audit.Contracts/AuditContracts.cs`); the idempotency table and `X-Client-Operation-Id` handling (`backend/src/Wrenchwell.Api/Infrastructure/ClientOperations.cs`, `app.idempotency_key`); the append-only idiom of `work_order_status_event` (M030: no UPDATE or DELETE grant, `tg_reject_delete`, update-reject trigger, actor_kind column, occurred_at and recorded_at); workflow state-table convention (`WorkOrderStateTable.cs`); rule data `RuleLookup`. NET-NEW: `stock_transaction` (SELECT and INSERT grants only), the balance trigger and row lock (INV-10), `IStockService` in Inventory.Contracts (reserve, issue, return, release used by `PartLineService` from R2, D18), the ledger and adjust screens, migration M059, the audit constants for `inventory.stock.*`.

Decision (D5): `stock_transaction` is APPEND-ONLY. Kinds: receive, issue, return, scrap, adjust, transfer_out, transfer_in, opening (import). Each row: part, bin, signed base quantity (numeric 18,4), unit cost snapshot (D6), reason, source record (work order part line, receipt line, count line or transfer; at most one), work order id and asset id where applicable, actor user, actor_kind human|import|rule|system|sync (sync reserved for Run 8; there is no `ai` value, so AI cannot write a stock figure), idempotency key unique per (organisation, key), occurred_at (server time; no client time in 1a) and recorded_at, `reverses_transaction_id` (nullable, unique: a row is reversed at most once), a nullable negative-balance flag reserved for Run 8 (INV-12). A correction is a NEW linked compensating transaction with a reason, never an edit or delete. Reserve is NOT a ledger row (D10): it is a reservation record (INV-15, R2) with its own audit events; count posts `adjust` rows linked to the count sheet (INV-28, R4); the row's list of eight verbs is therefore satisfied by seven ledger kinds plus the reservation record (spec-accuracy note, listed for Scott). Costing (D6): receive updates the organisation-wide moving average in the same transaction, new_avg = (on_hand_value + receipt_value) / (on_hand + received_qty); issue takes the current average; adjust up uses the current average; transfers do not change it (RS5); money is `numeric(14,4)` unit cost. Concurrency (D29): every stock-changing endpoint takes `X-Client-Operation-Id`; the insert takes the balance row lock so two writers serialize.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Storeroom defaults are "orchestrator default, to confirm with a practitioner". Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Gwendolyn Hebert [SME]: block any quantity change that does not come from a transaction; return and scrap are separate transactions [V persona sample voice].
- Anil Raman [SME] and Walter Fontaine [SME] (per Module D source): the ledger is part of the record trail; a correction is visible as a second row, not a quiet edit [INF].
- Failure modes [V grounding_B1]: direct SQL or API quantity write bypass (enforced by database grants and triggers, not the UI); two technicians on the same last unit; transactions against an inactive or cross-tenant part; adjust without reason; backdated transactions; idempotent retry duplicates; reserve exceeding available (R2).
- Backdating [INF]: in 1a there is no client-supplied time; occurred_at is server time. Lean: refuse any backdated field; the sync value is reserved for Run 8.
- Reversal rules [INF]: a reversal posts the exact negation at the same bin and unit cost, links the original, needs a reason and inventory.adjust, and cannot itself be reversed (a new correction is a fresh adjust). Reversing a receive whose stock was already issued would drive the balance negative and is refused unless the INV-12 override applies.
- Reservation as a transaction kind [U]: Module D lists reserve among transactions; the Addendum keeps it out of the ledger. Lean: follow the Addendum.
- Retention (RS8): the ledger is retained and never purged; there is no user DELETE (D25).
- The actor_kind values differ from `audit.audit_event` (user, service_account, system_job, operator, ai, contact, rule; M046): lean keep the ledger kinds on the ledger and map to the existing audit values when auditing (human to user, system to system_job, import to system_job with the batch id in the payload, rule to rule); the audit chain CHECK is not widened [U]; listed in CO-1.

## Acceptance

### INV-11-AC1: Receive (happy path)

- **Given** an Active part and an Active bin, and a user with inventory.receive
- **When** they receive 12 each with a reason "found stock" and a unit cost of 2.5000
- **Then** one `receive` row of +12.0000 is appended with actor, time, bin and cost snapshot, the balance is 12, the moving average updates in the same transaction, and `inventory.stock.received` is audited

### INV-11-AC2: Issue and return carry work order and asset

- **Given** 12 on hand, an open work order with an asset
- **When** an issue of 5 is posted through `IStockService` with the work order and asset, and 2 are returned linked to that issue
- **Then** an `issue` row of -5 and a `return` row of +2 are appended with work order id, asset id and the issue's unit cost, `inventory.stock.issued` and `inventory.stock.returned` are audited, and a return larger than the quantity issued on that line is refused with 422 (the parts panel UI is R2)

### INV-11-AC3: Adjust and scrap need a reason

- **Given** a user with inventory.adjust
- **When** they post an adjust or a scrap with no reason, or with whitespace only
- **Then** the answer is 422 with an inline error on the reason field and no row is written; with a reason the row is appended, `inventory.stock.adjusted` or `inventory.stock.scrapped` is audited, and an adjust over a rule-data threshold shows a warning but is not blocked in R1 [INF]

### INV-11-AC4: No direct quantity edit (negative)

- **Given** the application database role
- **When** a test runs UPDATE or DELETE on `stock_transaction`, an UPDATE or INSERT on `stock_balance` outside the trigger, or TRUNCATE
- **Then** each is refused (42501 or the WW triggers), the grants are SELECT and INSERT only, and no API endpoint accepts a quantity to set

### INV-11-AC5: Correction by linked reversal

- **Given** a wrong receive of 12
- **When** a user with inventory.adjust reverses it with a reason
- **Then** a new row of -12 with `reverses_transaction_id` pointing at the original is appended at the same bin, the original is untouched, `inventory.stock.reversed` is audited, a second reversal of the same row is refused (409 `already_reversed`), and a reversal of a reversal is refused

### INV-11-AC6: Reversal that would go negative (negative)

- **Given** a receive of 12 of which 10 were issued
- **When** the receive is reversed
- **Then** the answer is 409 `insufficient_stock` unless the INV-12 override conditions hold, and the original and balance are unchanged

### INV-11-AC7: Double issue of the last unit (negative)

- **Given** 1 on hand and two concurrent issue requests for 1 with different keys
- **When** both run in parallel (integration test with parallel requests)
- **Then** exactly one succeeds and the other answers 409 `insufficient_stock` with a clear message; on hand is 0, never -1, and one `issue` row exists

### INV-11-AC8: Idempotent retry

- **Given** an issue or receive with `X-Client-Operation-Id` K whose response was lost
- **When** the identical request is retried
- **Then** the first result is returned, one ledger row and one audit event exist, and the same key with a different body is refused as the existing mechanism does

### INV-11-AC9: Actor type recorded; no AI (negative)

- **Given** the actor kinds human, import, rule, system and sync
- **When** rows are written by a user, by a stock import (R4), by a rule job and by the system actor
- **Then** each row carries its kind and the matching actor; a row with kind `ai` is refused by the CHECK constraint and no endpoint accepts an AI actor; audit entries map the kind as described and carry no addresses or secrets

### INV-11-AC10: Inactive, retired and cross-tenant targets (negative)

- **Given** a Retired part, a Closed bin and an id from another organisation
- **When** a transaction targets each
- **Then** Retired part: 409 `part_retired`; Closed bin: 409 `location_closed`; other organisation's id: 404 with the same body as a missing record; nothing is written

### INV-11-AC11: Out-of-site and permission (negative)

- **Given** a user with inventory.issue at site S1 only
- **When** they post to a bin at site S2, or a user with inventory.view only posts any transaction
- **Then** the S2 bin answers 404, the view-only user gets 403, and nothing is written

### INV-11-AC12: Exact decimals and conversions in the ledger

- **Given** a part with base unit "lb" and a purchase unit "box" = 2.500000 lb
- **When** ten receipts of 0.1 lb and a receipt of 4 box are posted
- **Then** the balance is exactly 11.0000 lb, and the stored quantity is in the base unit only

### INV-11-AC13: Movement history screen

- **Given** many rows over several parts
- **When** the user filters scr-stk-ledger by part, bin, kind, work order, actor and date and pages through
- **Then** rows show signed quantity, running balance per part and bin, reason, source record link and reversal links; cost columns appear only with work_orders.view_costs; a user sees only rows of sites they can access

### INV-11-AC14: Audit event written for every write

- **Given** each transaction kind
- **When** it is posted
- **Then** exactly one matching `inventory.stock.*` audit event is written in the same unit of work (a failed audit write rolls the ledger insert back), with part, bin, quantity, reason and actor, and the registry structural test finds all names unique and three-segment

### INV-11-AC15: Phone dialog at 320 px

- **Given** a 320 px viewport
- **When** a storeroom user opens scr-stk-adjust
- **Then** the quantity field has a numeric keypad, bin and part pickers accept typed input and scan results, the reason is required and visible without scrolling the primary action away, and typed text is kept if the save fails

## Out of scope here

Reservation records and the parts panel on the work order (INV-15, WOM-21, R2); transfers (INV-13, R2); receiving against a PO (INV-24, R3); counts (INV-28, R4); stock import rows (INV-33, R4); FIFO or FEFO costing and variance posting (INV-14, 1.1, Run 16); lots and serials; refrigerant logging (INV-31, 1.1); offline accept-at-sync (Run 8).

## Open questions

- Backdating: lean none in 1a.
- Adjust above a rule-data threshold needing a second person: lean warn only in R1; second-person approval lands with counts (INV-28).
- Audit actor mapping for import and sync (listed in CO-1).

## Test notes

unit: moving-average formula, exact decimals, reversal rules, conversion. structural: ledger grants SELECT and INSERT only, update and delete reject triggers, actor_kind CHECK without ai, balance trigger present, no code path writes quantities outside `IStockService`, audit name registry. integration (`Run5/`): all kinds, parallel last-unit issue (409 for exactly one), idempotent retry, reversal, 403, 404 (out-of-site, cross-tenant), audit rollback, balance equals ledger. isolation: ledger class with "Isolation" in its name, owner-context negative control. frontend vitest: dialog and filters. E2E `run5-r1.spec.ts` desktop (receive, adjust, reverse) and `@phone` (dialog).

## Closure

Resolved in Run 5 (R1-R4): append-only ledger with receive without PO, adjust, scrap, reversal, work order issue and return, transfers, receiving against purchase orders and return to vendor, count variance posts, and opening rows by the stock_levels import (R4).

Evidence: Run 5 round R4 on branch feature/20261107-wrenchwell-run5 (R4 commit; red against fbbc1eb, green R4 integration 85/85 and structural 57/57, E2E run5-r1..r4 on the Developer stack, full backend regression). Disposition: resolved, verified by automated tests; not yet live-verified in an orchestrator walk (Gate 5).

## Run 9 wording amendment (AM-17)

Amended text (AM-17, Run 9; docs/requirements/run9-amendment-log.md): "A pack can add transaction types beyond this list (for example add to appliance, recover from appliance), each with a reversal rule; a reversal is a new linked transaction, never an edit; the core rules above stay (PEN-18)."

Amended by AM-17 (Run 9); built by PEN-18 (R2) and PEN-08 (R1).
