# Runbook: undoing a stock, parts or vendor import

**Date:** 2026-11-08 (Run 5 close-out, CO-R5-3). **Status: R4 (contract; verify against code at Gate 4)** for the three Run 5
templates (`parts`, `stock_levels`, `vendors`). The import framework itself (dry run, commit, undo) is the existing
Imports module (`Wrenchwell.Modules.Imports/ImportService.cs`) in use since Run 1. **Who:** a person holding the import
verb (`inventory.import` or `purchasing.import`) and `imports.create`. Requirement: INV-33.

## Before committing

1. Use the wizard's template for the target (Parts, Stock levels, Vendors). Maximum rows: the tenant import limit and, for
   Run 5, `inventory.import` `max_rows` (5000).
2. **Always run the dry run** and read the error report. A storeroom the importer may not import into is reported as
   `storeroom_not_found` (the same wording whether it does not exist or is out of site). Cells in the error report are
   neutralised against spreadsheet formulas.
3. Take a backup before a large import ([restore.md](restore.md)).
4. Stock levels: for a part and bin with no ledger rows yet the import posts an **opening** movement
   (`inventory.stock.opened`); otherwise it posts a delta `adjust` with the reason "Import", or reports the row Unchanged.
   A balance is never written directly.

## Undoing

An undo is allowed only for a **committed** batch and only when nothing the batch created has been used since; the wizard
shows the blocker if there is one. Undo retires or closes each created record as its module requires and marks the batch
undone with one audit event. Records the batch only updated stay as they are.

- **Parts or vendors created by the batch:** undone by retiring or deactivating them. A part that already has stock or a
  ledger row cannot be undone this way (use Retire part after the stock is moved or adjusted away).
- **Stock levels:** ledger rows are append-only. Undoing the stock effect means reversing `adjust` rows
  (`inventory.stock.reversed`), possible only when no later movement touched the same part and bin. If later movements
  exist, correct with an adjustment or a count instead ([count-posting.md](count-posting.md)).
- **If undo is refused,** do not use SQL. Fix forward with reversals, adjustments, retire or deactivate, each with a reason.

## After

Check the batch status in Imports, the part ledger and the audit trail (`inventory.import.committed` or
`purchasing.import.committed`, then the undo event). Run the consistency check in
[stock-reconciliation.md](stock-reconciliation.md).
