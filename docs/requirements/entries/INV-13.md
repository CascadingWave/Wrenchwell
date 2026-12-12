---
id: INV-13
title: "Transfers between bins, storerooms and sites with an in-transit state"
module: "Parts, inventory and purchasing (INV)"
priority: Should
phase: run5
slice: S4
status: Closed
resolved: 2026-11-07
source: "Business_Requirements/cmms-business-requirements-D-parts-inventory-purchasing.md row INV-13; Runs/Run5/work/grounding_B.md row INV-13, A14, A16; Architecture Addendum Run 5 D13, D6, D5; PR03 5.3; PD25"
parent: "INV-13 (Module D, Should, 1a-S). Evidence CMP 3/4; SME:GH; PR03 5.3. PD25 accepted, confirmation advised. Round R2."
decisions: ["Addendum D13", "Addendum D6", "Addendum D5", "Addendum D23", "Addendum D24", "RS5", "RS6", "A14", "A16"]
owner-overlap: "INV-09 (storerooms and bins), INV-10 (in transit quantity), INV-11 (ledger kinds transfer_out and transfer_in), AST-17 (rotating asset transfer is separate), INV-34 (Later)"
screens: ["scr-stk-transfer-list", "scr-stk-transfer-form", "scr-stk-ledger"]
components: ["transfer-form", "transfer-receive-dialog", "in-transit-aging-chip"]
---

# INV-13 - Transfers with an in-transit state

## Requirement

Full source text (Module D, controlling): "**Transfers** between bins, storerooms and sites, with an in-transit state. **Transfer cost rule (PR03 5.3):** the part moves at the cost recorded at the source; the receiving storeroom's average cost is recalculated; any transfer fee is a separate cost line (rule to be confirmed by a storeroom practitioner)."

Source: CMP 3/4; SME:GH; PR03 5.3. Open: none. PD25 accepted, confirmation advised. Priority Should (phase 1a-S), slice S4, round R2.

Screens: scr-stk-transfer-list (list with state, age flag, site filter), scr-stk-transfer-form (create, ship, receive, cancel). Menu: Parts group, Stock. Permission area: inventory.transfer (own verb, D23), site-scoped; inventory.view to see.

Design (D13, D5, D24):
- `stock_transfer` (TRF-nnnnnn from numbering kind `transfer`, R1) with lines (part, quantity, from bin, to bin). State table: Draft > In transit > Received | Cancelled. Ship posts a `transfer_out` ledger row at the source bin (quantity leaves on hand and counts as In transit, never as available); receive posts a `transfer_in` row at the destination bin. A receive of less than shipped keeps the transfer In transit for the balance [INF]; more than shipped is refused. Cancel in transit returns the unreceived quantity to the source bin by compensating rows (linked, never an edit).
- Cost (D6, RS5): the part moves at the source cost, and because the moving average is held per part org-wide, a transfer between locations of one organization does not change it. Module D says the receiving storeroom's average is recalculated; with an org-wide average there is nothing to recalculate. This is PD25 as written, "confirmation advised", an RS item. A transfer fee is not built here (a separate cost line is a later item).
- Cross-site (A16, RS6): creating and shipping need inventory.transfer at BOTH sites (the source and the destination), receiving needs it at the destination; a destination outside the user's scope answers 404.
- Aging: a transfer In transit longer than rule-data days (default 7) shows an aging flag and one in-app notice to storeroom users at the destination site; computed at read, so no audit event.
- A move within one storeroom may use "Move now", which ships and receives in one transaction (two ledger rows, state Received) [INF; to confirm].
- Idempotency: ship, receive and cancel take `X-Client-Operation-Id` (D29).

Reuse status:
- NET-NEW: `stock_transfer` and lines, the service and screens, the state table, the aging flag. Grounded by search for transfer on parts: only `asset_transfer` (a different record, assets) exists [V grounding_A section 2.14].
- REUSE: ledger and balance trigger from R1 (D5), `INumberingService.NextAsync` (`Config.Contracts`) with the new kind and the baseline-config row (D24), `INotifier` (`Notifications.Contracts/NotificationContracts.cs:8-39`), `RuleLookup` for the aging days, `IAuditWriter`, `HasForSite(area, action, siteId)` (`EffectiveAccess`) [V grounding_A sections 2.4, 2.5, 2.9, 2.13].

Audit events (registry): `inventory.transfer.created`, `inventory.transfer.shipped`, `inventory.transfer.received`, `inventory.transfer.cancelled`. The ledger rows carry the transfer id as source; no separate `inventory.stock.transferred` name is used (the registry has none) [INF].

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified. Everything below is "orchestrator default, to confirm with a practitioner" (PD25).

- Gwendolyn Hebert [SME]: in transit is neither here nor there: it must not be counted at the source or at the destination, and not as available [V grounding_B INV-10 and INV-13 failure modes].
- Gwendolyn Hebert [SME]: a transfer nobody receives is a stuck record; show its age and tell the destination [V grounding_B failure modes].
- Gwendolyn Hebert [SME]: receiving a different quantity than sent is a variance to explain, not a silent adjust [V grounding_B].
- Raymond Guidry [INF]: cost moves with the part; no transfer may change a closed order's cost.
- Terrence Boudreaux [INF]: cross-site means two sets of permissions; neither site can pull stock out of the other alone (RS6, conservative).

## Acceptance

### INV-13-AC1: Bin to bin in one storeroom (happy path)

- **Given** 10 of a part in bin A1 and a user with inventory.transfer at the site
- **When** they create a transfer of 4 from A1 to A2 and use Move now
- **Then** A1 has 6 and A2 has 4, two ledger rows exist (transfer_out, transfer_in), the transfer is Received, on hand in total is unchanged, and `inventory.transfer.created`, `.shipped` and `.received` are audited

### INV-13-AC2: In transit between storerooms

- **Given** a transfer of 5 from storeroom S1 to storeroom S2 (same site) in Draft
- **When** it is shipped
- **Then** a transfer_out row reduces S1 on hand by 5, the 5 show as In transit (INV-10) and not as available at either storeroom, and the state is In transit with the ship time and actor

### INV-13-AC3: Receive completes the transfer

- **Given** the In transit transfer
- **When** a user with inventory.transfer at the destination receives 5 into bin B1
- **Then** a transfer_in row adds 5 to B1, In transit falls to 0, the state is Received, and the unit cost of the part is unchanged (org-wide average, RS5)

### INV-13-AC4: Short receipt keeps the balance in transit (variance)

- **Given** a shipped transfer of 5
- **When** 3 are received and the user records a reason
- **Then** 3 are on hand at the destination, 2 stay In transit, the state stays In transit, and receiving 4 more is refused with 409 (over the shipped quantity)

### INV-13-AC5: Cancel in transit returns to the source (compensating)

- **Given** a transfer In transit with 3 already received of 5
- **When** a user cancels it with a reason
- **Then** the 2 unreceived return to the source bin by a linked compensating row, the state is Cancelled, nothing is edited or deleted, and `inventory.transfer.cancelled` is audited

### INV-13-AC6: Cross-site needs permission at both sites (negative)

- **Given** a user with inventory.transfer at Site A only, a storeroom at Site B, and a second user with it at both
- **When** the first tries to create a transfer A to B, and the second does so
- **Then** the first is refused (the Site B storeroom answers 404 and is not offered), the second succeeds; the receive at B needs inventory.transfer at B

### INV-13-AC7: Stock refusals (negative)

- **Given** a source bin with 2 on hand and 1 reserved
- **When** a user ships 2, ships 3, transfers to the same bin, transfers a retired part, or transfers to a Closed location
- **Then** shipping 2 is refused because only 1 is available (the reserved unit stays), 3 is refused as over on hand, and each other case is refused with a field error; on hand is unchanged by every refusal

### INV-13-AC8: Aging flag

- **Given** a transfer In transit for more than the rule-data days (default 7)
- **When** the list is read and the daily sweep runs twice
- **Then** the row shows an aging flag, storeroom users at the destination get one in-app notice, and the second run adds none

### INV-13-AC9: Idempotent retry and double click

- **Given** a ship request whose response was lost, then a second ship click on the same transfer
- **When** the first is retried with the same X-Client-Operation-Id, and the second is sent as a new request
- **Then** the retry returns the first result with one transfer_out row; the second is refused with 409 because the state is already In transit

### INV-13-AC10: Cost rule recorded for confirmation

- **Given** a part with a moving average of 2.5000 and a transfer between storerooms
- **When** the transfer is received
- **Then** the average is still 2.5000, the screen help text says "Moves at source cost; confirmation advised", and the change set lists the rule for a storeroom practitioner

### INV-13-AC11: Scope and tenant isolation (negative)

- **Given** a user of organization B and a user limited to Site A looking at a Site B to Site C transfer
- **When** each requests the transfer by id
- **Then** 404 with the body of a missing record, and list, export and search never include it

## Out of scope here

A transfer fee line; transfer of rotating assets (AST-17); transfer of stock in transit by a carrier tracking number; scrap on receive (use adjust); transfer of tools (custody, INV-29, closed); automatic transfer proposals from reorder (INV-34, Later).

## Open questions

- Partial receipt keeps the transfer In transit: lean yes; the state table stays three states.
- Same-storeroom Move now: lean yes.

## Test notes

unit: state table, cost unchanged, quantity arithmetic. integration: parallel ship and receive, cross-site permissions at both sites, compensating cancel, aging sweep idempotent, an existing org gets the TRF sequence row (D24), isolation class for `stock_transfer` and its lines with owner-context negative control. structural: audit names; numbering CHECK includes the new kind. E2E: transfer list and form on desktop; receive on a 320 px phone (`@phone`) [INF].

## Closure

Resolved in Run 5 R2: transfers (TRF- numbers) Draft > In transit > Received | Cancelled; ship posts transfer_out per line, receive posts transfer_in for the received quantity with a shortfall reason (K213), cross-site receipt needs inventory.transfer at both sites (RS6), cancel in transit posts compensating rows; in transit shown on the part list. NOT built: the aged-transfer digest (K211, R4). Evidence: R2TransferTests, run5-r2 E2E. Disposition: resolved, live-verified.
