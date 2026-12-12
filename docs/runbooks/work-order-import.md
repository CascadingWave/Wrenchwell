# Runbook: historical work order import (WOM-44)

**Status: R7a - if built.** At build `344590d` there is no work order import: the state table carries the import
transition (WO17, event `workorders.workorder.imported`) but nothing executes it. Round R7a builds it under fork F130 and
may defer it (it is the one deferral candidate of R7a). **Confirm every step below against the code at R7 close, or
replace this page with "deferred" and the reason.**

**Applies to:** installed and hosted editions. **Who:** an administrator holding `imports.create` and
`work_orders.import` (F130; the entry's "administer" was overruled).

## Planned procedure (R7a contract)

1. Export the old system's closed work orders to CSV using the downloadable template of the import wizard (the existing
   Imports module wizard with the target "work orders").
2. Upload, map columns, validate. Each row needs a `legacy_number`; it must be unique in the organization (a repeat is
   refused as a duplicate).
3. Run the **dry run** and read the error report. Error report cells are neutralised against spreadsheet formulas
   (`Csv.Neutralise`).
4. **Commit.** Committing cannot be undone.
5. Imported orders arrive **Closed** (the state table also allows Cancelled), flagged imported, excluded from KPIs,
   sealed **unsigned** and labelled as imported. Whether they take addenda and whether reopen is refused for them is to
   be confirmed at R7 close.

## Checks after import (to confirm at R7 close)

- The count of imported orders equals the committed row count.
- Audit trail shows `workorders.workorder.imported` per order.
- Imported orders do not appear in response-time or completion KPIs.
- Nothing was imported into another organization (the import runs in the caller's organization under row-level
  security).

## Rollback

There is no delete. A wrong import is corrected by addenda, or by restoring the pre-import backup into a clean database
([restore.md](restore.md)) before anyone works on the data. Take a backup ([restore.md](restore.md), `backup.sh`) before
committing a large import.
