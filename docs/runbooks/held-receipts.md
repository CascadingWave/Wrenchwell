# Runbook: held receipts (over-receipt and price variance)

**Date:** 2026-11-08 (Run 5 close-out, CO-R5-3). **Applies to:** the Run 5 build. **Who:** a person holding
`purchasing.approve` (not the person who received). Requirements: INV-24; code
`Wrenchwell.Modules.Purchasing/ReceivingService.cs`; rule data `purchasing.receiving`.

## Why a line is held

At the default tolerance of **0 percent**, receiving more than the open quantity on a purchase order line puts the
excess on a separate **Held** line (reason `over_receipt`), and a unit price different from the ordered price holds the
whole line (reason `price_variance`). A Held line posts **nothing** to the stock ledger and does not change the on order
or on hand figures until it is decided. The approvers at the site get the notice `purchasing.receipt_held`.

## Procedure

1. Receiving, filter **Held**. Open the line: quantity, ordered and received price, packing slip reference.
2. Check the delivery against the packing slip and ask the receiver. Decide:
   - **Approve** (reason required): the receive row is posted to the ledger now, the price is recorded in the price
     history (`purchasing.price.recorded`) and the order state is recalculated. Audit `purchasing.receipt.accepted` with
     kind `held_approved`.
   - **Decline** (reason required): nothing is posted. Audit `purchasing.receipt.returned` with kind `held_declined`.
     Arrange the return with the vendor outside Wrenchwell.
   - **Value band (Run 6 CO-R6-7 item 2):** approving a held line whose whole value (quantity x received price) passes a
     `purchasing.approval` rule row that requires `administer` (the same rows as requisitions, category `any`) needs
     `purchasing.administer` at the site; an approve-only person is refused 403 `needs_administer` and the screen shows the
     required level. Decline is not level-gated.
3. **The receiver cannot decide their own held line**, and a receiver may not be the requester or the approver of the
   requisition (409 `receiver_conflict`). Ask a second person.
4. If stock was already put away and must go back to the vendor, use **Return to vendor** on the accepted line (a new
   receipt line of kind return, with a compensating ledger row at the original cost). It is refused 409
   `insufficient_stock` when the stock is no longer on hand; first resolve that with a transfer, count or adjustment.
5. A receipt cannot be edited. A double click or a retry returns the stored receipt (same operation id); it does not post
   twice.

## If tolerance should change

The tolerances are rule data (`over_receipt_tolerance_pct`, `price_variance_tolerance_pct`, both 0 by orchestrator
default, to confirm with a practitioner). Changing them is an administrator action with its own audit entry. Do not change
them to clear a backlog of held lines.
