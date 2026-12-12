# Runbook: transfers stuck in transit

**Date:** 2026-11-08 (Run 5 close-out, CO-R5-3). **Applies to:** the Run 5 build. **Who:** a person holding
`inventory.transfer` at the source and destination site (a cross-site transfer needs both), and an administrator for
shortfall adjustments. Requirements: INV-13; code `Wrenchwell.Modules.Inventory/TransferService.cs`.

## What "in transit" is

Shipping a transfer posts `transfer_out` ledger rows at the source and sets the transfer to In transit. The stock is then
neither at the source nor at the destination: it is counted as **In transit** for the destination storeroom (the sum of
shipped minus received on in-transit transfers). Receiving posts `transfer_in` rows for the quantity that arrived.

## Finding stuck transfers

- Stock, Transfers: filter state In transit. A transfer older than the rule `inventory.stock` `in_transit_aging_days`
  (default 7) shows an **Aged** chip.
- R4 contract (verify against code at Gate 4): a daily Worker sweep sends the digest `inventory.transfer_aged` to the people
  who hold `inventory.transfer` at the site.

## Procedure

1. **Ask the receiving storeroom** whether the goods arrived. Open the transfer and its lines.
2. **Arrived (fully or partly):** "Receive at destination", enter the quantity received per line and the bin. A shortfall
   needs a shortfall reason and `inventory.adjust` at the destination. The shortfall is recorded on the line (shipped
   minus received) with its reason; no stock is posted for it at the destination, because it never landed.
3. **Never arrived and will not:** if the goods are lost, receive the transfer with quantity 0 and a shortfall reason.
   If the transfer was a mistake and the goods are still at the source, **cancel the transfer** (reason required). Cancel
   in transit posts compensating `adjust` rows at the source that reverse the `transfer_out` rows
   (`inventory.stock.reversed`), so the stock returns to the source bins.
4. **Receive is refused** with "Needs transfer permission at the destination site" for a person without the verb there.
   Ask a person who holds it; do not widen permissions to get around it.
5. Check the part: on hand at the source and destination, and In transit, now add up. Run the consistency check in
   [stock-reconciliation.md](stock-reconciliation.md) if anything looks off.

## Do not

- Do not post a manual receive at the destination to "fix" a transfer: it would count the stock twice.
- Do not edit or delete a transfer row or a ledger row.
