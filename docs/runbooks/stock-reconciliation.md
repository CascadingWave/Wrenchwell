# Runbook: stock reconciliation (ledger versus balance)

**Date:** 2026-11-08 (Run 5 close-out, CO-R5-3). **Applies to:** the Run 5 build. **Who:** an administrator holding
`inventory.administer`, plus the IT person who runs Wrenchwell for the database steps. Requirements: INV-10, INV-11,
INV-12; forks in `docs/requirements/run5-decision-register.md` (K235 for the checks). Security view:
[../security/run5-threat-model.md](../security/run5-threat-model.md) section 1.

## The rule

The quantity on hand of a part in a bin is the sum of its ledger rows (`app.stock_transaction`). The balance table
(`app.stock_balance`) is a projection that a database trigger updates in the same transaction as each ledger row. **The
ledger is the truth. Never rewrite a balance with SQL, and never edit or delete a ledger row.** The application has no
route that writes a balance, and the database role used by the application cannot.

## Checking consistency

- **On demand (R4 contract; verify against code at Gate 4):** `GET /api/v1/inventory/consistency` (permission
  `inventory.administer`) compares every balance with the sum of its ledger rows and answers
  `{checked, mismatches: [{partId, locationId, balance, ledgerSum}]}`. An empty list is a pass.
- **Nightly (R4 contract; verify against code at Gate 4):** the Worker job `InventoryBalanceCheckJob` runs the same check
  for each organization under its own advisory lock. A mismatch sends the notice `inventory.balance_mismatch` to the
  organization's administrators and records the job result. The job never changes a balance.
- **Until R4 is verified,** the IT person can run the same comparison read-only in a database session scoped to one
  organization (the database name is always given explicitly, see the [README](README.md)): sum `quantity_base` of
  `app.stock_transaction` by part and bin and compare it with `on_hand` in `app.stock_balance`. Change nothing.

## If there is a mismatch

1. **Stop and note** the part, the bin and the two figures. Do not post "make it right" movements yet.
2. Check the audit trail and the ledger history of the part (Stock, filter by part): look for a movement posted in the
   wrong bin, a missing reversal, or a transfer stuck in transit ([stuck-in-transit-transfers.md](stuck-in-transit-transfers.md)).
   A quantity that "looks wrong" on the shelf is a count question, not a mismatch: the ledger and the balance agree and the
   shelf differs. Use a count ([count-posting.md](count-posting.md)) or an adjustment with a reason.
3. **Fix a wrong movement with a reversal** (Stock, the row, "Reverse transaction", reason required). A reversal is a new
   `adjust` row that points at the original. A reversal cannot be reversed; post a new movement instead.
4. **Fix a wrong quantity with an adjustment** (`inventory.adjust`, reason code required) or a count.
5. If the balance and the ledger sum still differ after the steps above, treat it as an incident ([incident.md](incident.md)):
   a mismatch between the two means the trigger did not run or a database role has more rights than designed. Keep the
   database as it is, take a backup ([restore.md](restore.md)) and escalate. Do not "repair" the balance row.

## After the fix

- Run the on-demand check again; the mismatch list must be empty.
- The audit trail shows `inventory.stock.reversed` or `inventory.stock.adjusted` with the actor and the reason.
