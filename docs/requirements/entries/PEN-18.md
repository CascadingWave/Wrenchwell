---
id: PEN-18
title: "Pack-supplied stock transaction types with a reversal rule"
module: "Pack enablement (PEN, Module K)"
priority: Must
phase: run9
slice: "K"
round: "R2"
status: Resolved
source: "K file row PEN-18 (K2, Must, Run 2); CG-14; F5 CG9; REF-09, 14, 15; INV-31; grounding K2.md PEN-18"
tag: PARTIAL
decisions: ["Addendum D22", "Addendum D3 (decimals)", "Addendum D28", "Addendum D30", "BR D10"]
owner-overlap: "INV-11 (transactions; amended by AM-17), INV-01 and PEN-08 (exact decimals, R1), INV-31 (AM-17 text), PEN-41 and following (pack stock model), PEN-13 not required"
screens: []
components: []
---

# PEN-18 - Pack-supplied stock transaction types with a reversal rule

## Requirement

Full source text: "**Pack-supplied transaction types.** A pack can add stock transaction types (add to appliance, recover from appliance) beyond INV-11, each with a **reversal rule** (a reversal is a new linked transaction, never an edit). Core rules stay: reason for adjustments, actor type, no direct quantity edit"

Row facts: priority Must; phase Run 2; source CG-14; F5 CG9; REF-09, 14, 15; INV-31; open question: none.

## Grounding

Tag: PARTIAL. REUSE: the append-only ledger, the reversal mechanism (a linked `adjust` row, A8 "no ninth kind"), the advisory lock and remaining-quantity checks, the core rules (reason 3 to 500 characters, actor kind, no direct edit, no DELETE or UPDATE grant), the permission verbs, the audit names. NET-NEW: a per-organization table of pack transaction types, a nullable link column on the ledger, trigger reads of the type row, one posting event.

- `app.stock_transaction` M059 `M059_InventoryCore.sql:513`: `kind` CHECK of eight (`receive, issue, return, scrap, adjust, transfer_out, transfer_in, opening`), `quantity_base numeric(18,4) <> 0`, `reverses_transaction_id`, `actor_kind CHECK IN ('human','import','rule','system','sync')` (no AI), idempotency key, append-only; `ck_stock_transaction_sign` line 546 (sign by kind); `ck_stock_transaction_reverses` line 551.
- Trigger `app.tg_stock_transaction_check` (M059 about 607-620, replaced in `M067_InventoryGate4.sql:30`); `ck_stock_transaction_reversal_remaining` M067 line 70; service side `StockLedger.cs` about line 55 (advisory lock, "a reversal undoes at most what is still un-reversed").
- Kinds in code: `LedgerKinds` (`Wrenchwell.Modules.Inventory.Contracts/InventoryContracts.cs:98-113`); event choice `StockLedger.EventOf` (`StockLedger.cs:225`); names `inventory.stock.received/issued/returned/scrapped/adjusted/opened/reversed` (`InventoryEvents.cs:21-28`).
- Reason rule at `StockLedger.cs:44` and `StockService.cs:221,229`; no direct quantity edit by grants and `app.tg_stock_balance_apply` (M067 line 17).
- Movements are tied to `part_id` and `bin_id` (`fk_stock_transaction_bin_id` mandatory); not found by "appliance", "cylinder", "refrigerant" in Inventory.

SAF findings (all five): SAF-18a INV-11 says "receive, reserve, issue, return, scrap, adjust, transfer, count" but the ledger has eight kinds (transfer_out, transfer_in, opening) and reservation and count are not ledger kinds (`stock_reservation` is a table; counts post as adjust, INV-11 decision D5); "beyond INV-11" starts from the eight built kinds. SAF-18b transaction types are not data: they sit in the CHECK list, `ck_stock_transaction_sign`, `LedgerKinds`, `EventOf`, the stock projection trigger, imports (`StockLevelImport`) and the INV-11 entry. SAF-18c the reversal rule is one global rule (adjust, opposite sign, same bin) and needs `inventory.adjust`; a pack rule needs per-type data. SAF-18d quantity scale is 4 (PEN-08 is a separate row). SAF-18e a refrigerant add or recover moves stock between a cylinder and an appliance (an asset), not part and bin; the ledger has `asset_id` as context and a mandatory bin.

## Design

- Interpretation of D22 ("the CHECK list becomes catalog-driven additively"): the eight built-in kinds and the sign rule stay exactly as they are. A pack type is a data row that maps to one built-in base kind, which fixes its sign. This keeps every existing CHECK, projection trigger and import unchanged and still lets a pack add types as data. If a later pack needs a sign the eight kinds cannot express, the CHECK is widened by drop and re-add under the same name (M043, M066 pattern) in that pack's run.
- New tenant table `app.pack_transaction_type` (conventions pattern, no DELETE grant, `code` immutable): org_id, id, pack_code, code (unique per organization), label, base_kind (receive, issue, return, scrap, adjust), target_kind (`bin` or `asset`), requires_reason boolean (CHECK: always true when base_kind is adjust), reversal_allowed boolean, reversal_verb (an existing inventory verb, default adjust, so no permission CHECK widening), allow_import boolean default false, active boolean. Filled from pack content at pack switch-on (D1). Example rows from the test pack: `test_pack_add_to_appliance` (base issue, target asset, reversal allowed) and `test_pack_recover_from_appliance` (base receive, target asset, reversal allowed).
- Additive column on `app.stock_transaction`: `pack_transaction_type_id uuid NULL` with FK (org_id, pack_transaction_type_id). Appliance destination (SAF-18e): when the type's target_kind is asset, `asset_id` (already on the row) is required and names the appliance; the bin is the cylinder or tank storage location; the appliance-side charge is not a ledger balance (it is a calculation, PEN-06 and the pack).
- Trigger `app.tg_stock_transaction_check` replaced with `CREATE OR REPLACE FUNCTION` (M067 pattern): when `pack_transaction_type_id` is set, the row's kind must equal the type's base_kind (or be an `adjust` reversal carrying the original's type id), target asset needs `asset_id`, and a reversal of a row whose type has `reversal_allowed = false` is refused (WW001, constraint `ck_stock_transaction_pack_reversal`). Rows without a type are checked exactly as today.
- Reversal rule: still a new linked `adjust` row (opposite sign, same part and bin, never more than is left), now also carrying the original's type id; the posting permission is the verb of the base kind; the reversal permission is the type's `reversal_verb` (default `inventory.adjust`). The core rules stay: reason for adjustments, actor kind (an AI actor is refused, D30), no UPDATE or DELETE grant.
- Service: `StockLedger` and `StockService` read the type row (cached per request); `EventOf` returns the new `InventoryEvents.PackPosted` for a typed row and the existing `inventory.stock.reversed` for a reversal. Imports use a typed row only when `allow_import` is true.
- Endpoints: `GET /inventory/transaction-types` (inventory.view); the existing receive, issue, return, scrap and adjust movement routes accept an optional `packTypeCode` with `.RequiresOperationId()` as built; permission is the base kind's verb (inventory.receive, inventory.issue, inventory.adjust and so on).
- Audit events (same transaction): `inventory.stock.packposted` (new constant in `InventoryEvents`, catalog); reversal reuses `inventory.stock.reversed`.
- Retention record types: `stock_transaction` is already registered; `pack_transaction_type` is reference data (exemption row in `docs/audit/table-registration.md`).
- Screens: none new; the existing movement forms get a type selector and the ledger list shows the type label (existing components).
- RS items: audit, AI refusal, retention (ledger is kept), isolation (RLS and site-bound storerooms).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Gwendolyn Hebert [SME]: refrigerant moves must read like any other stock move with a reason and a person; a reversal that edits the first line would break the count.
- Walter Fontaine [SME]: the reversal has to be a visible second line linked to the first, because a leak-repair record is audited by both lines.

## Acceptance

### PEN-18-AC1: add to appliance posts a typed row
- **Given** Alpha's storeroom bin CYL-22 holding "40.0000" lb of part R-410A, appliance asset RTU-3, and the pack type `test_pack_add_to_appliance` (base issue, target asset)
- **When** a storekeeper with inventory.issue posts quantity "-4.2500" with `packTypeCode` `test_pack_add_to_appliance`, asset RTU-3 and reason "Topped up after leak repair" on 2027-03-15
- **Then** one `app.stock_transaction` row exists with kind issue, the type id, asset RTU-3 and actor kind human; the CYL-22 balance reads "35.7500"; `inventory.stock.packposted` is audited in the same transaction

### PEN-18-AC2: the reversal is a new linked row, never an edit
- **Given** the posting of AC1 and the type `reversal_allowed` true with reversal verb adjust
- **When** a user with inventory.adjust reverses it on 2027-03-16 with reason "Posted to the wrong appliance", and then tries to reverse it again
- **Then** a new adjust row with quantity "4.2500" and `reverses_transaction_id` pointing at the original exists carrying the same type id, the original row is unchanged, the balance is "40.0000", `inventory.stock.reversed` is audited, and the second reversal is refused by the existing remaining-quantity rule (`ck_stock_transaction_reversal_remaining`) with no new row

### PEN-18-AC3: refusals that stay (negative)
- **Given** a type `test_pack_recover_from_appliance` with `reversal_allowed` false, an adjust-based pack type, and the core rules
- **When** (a) a user reverses a recover posting, (b) a typed adjust is posted with no reason, (c) a posting names an unknown type code, (d) an AI actor posts, (e) ww_app tries `UPDATE app.stock_transaction SET quantity_base = ...`
- **Then** (a) 409 `reversal_not_allowed` ("This transaction type cannot be reversed. Post a new transaction instead."), (b) 422 reason required (existing refusal), (c) 404 `transaction_type_unknown`, (d) 403 and no row, (e) permission denied by the grants; no ledger row changes in any case

### PEN-18-AC4: tenant and site isolation with negative control
- **Given** Alpha's type rows, an administrator of organization Bravo without the pack, and an Alpha user whose sites exclude the storeroom's site
- **When** Bravo calls `GET /inventory/transaction-types` and posts with `packTypeCode` `test_pack_add_to_appliance`, and the out-of-site user posts the same
- **Then** Bravo's list holds no Alpha type; both posts answer 404 with the same body as an unknown type and no row is written; the negative controls post as an Alpha user with the site (201) and read Alpha's types as the owner context

### PEN-18-AC5: repeated and concurrent postings (idempotency and concurrency)
- **Given** the AC1 posting with `X-Client-Operation-Id` 0192f0bb-2222-7000-8000-000000000002 sent twice, and two users reversing the same original at the same moment
- **When** both requests of each pair commit
- **Then** the first pair leaves one row (the second call returns it); of the reversal pair exactly one succeeds (advisory lock) and the other gets the remaining-quantity refusal; the balance is "40.0000", not "44.2500"

### PEN-18-AC6: built-in kinds are untouched
- **Given** the eight built-in kinds with no type id
- **When** a receive of "10.0000" and an issue of "-2.5000" are posted, and a pack type with base issue is posted with a positive quantity "2.5000"
- **Then** the built-in rows post as before (same events, same sign rule); the wrong-sign typed row is refused by the existing sign rule (`ck_stock_transaction_sign`) and nothing is stored

## Deferred

Appliance-side balances (how much charge an appliance holds) are not ledger balances; they belong to the HVAC pack calculations (PEN-06, PEN-08, R1) and the pack stock model (PEN-41 and following). The exact decimal and unit conversion rules are PEN-08 (R1).

## Resolution (Run 9 R2)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 024c545 (QA, before the code) and e0b5d4c (attribute list); code 677f34a (M089-M094, pack records, record signature, levels, retention floor and anchors, attributes and zone corrections, pack transaction types), 63b70ef (test repairs at their cause, K579), e0b5d4c (screens), the close-out commit after it (attribute list, sweep link).
- Suites: unit 2211/2211; structural full 1213/1214 then the one red (route sweep link) fixed and 90/90 re-run; integration Run9 408/408, broad slice (retention, records, signatures, closeout, addenda, export, inventory, stock, site schedule, assets, isolation, identity, grants, provisioning) 2186/2187 (R9-F1 pre-existing, order-dependent); frontend unit 1842/1842; E2E run9-r2 4/4 three times (first pass 4/4 after the spec and attribute-list fixes), @phone pass, run9-r1 3/3, route sweep 2/2, chains records-r2, assets-r4, run5-r1 21/21; 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
