# Run 3 - CSV exports of work orders and requests

**Status: R7a, not built at `344590d`.** The work order list CSV (WOM-38), the request list CSV (WRQ-12 AC4) and the
`requests.export` permission are being built in round R7a under fork F124. This page records the rules of the R7a
contract so they can be checked against the code at R7 close; every line below marked "R7a" must be confirmed then.

## What exists today

- The only spreadsheet formula guard in the code is `Csv.Neutralise` in
  `backend/src/Wrenchwell.Modules.Imports/Csv.cs` (Run 1 R6f finding 8): a cell that starts with a formula trigger, after
  any leading single quotes, gets one more leading `'`; `Csv.Restore` reverses it exactly. It is used for the import error
  reports handed back to people (`ImportService`).
- Existing exports (audit trail and security events CSV in `RecordsEndpoints.cs`, the records export service, the tenant
  export of `docs/runbooks/tenant-offboarding.md`) are unchanged in Run 3 up to R6.
- No Run 3 screen offers Export CSV at `344590d`.

## What R7a adds (contract F124; to confirm)

| Rule | Planned behaviour |
|---|---|
| One writer | one server CSV writer in SharedKernel; Imports delegates to it |
| Formula neutralisation | cells starting with `=`, `+`, `-`, `@`, tab or carriage return are neutralised; tested with a title `=1+1` in the E2E |
| Same scope as the list | the export uses the list's filters, the caller's site scope and the organization's row-level security |
| Costs | cost columns only for `work_orders.view_costs` holders |
| Permission | work orders: `work_orders.export`; requests: new verb `requests.export`, granted to Administrator, Supervisor/Approver and Auditor, added in the four permission places (code, system seed, upgrade areas, baseline). **RS (export, roles)** |
| Audit | `workorders.workorder.exported` and `requests.request.exported` with the filter and the row count, never the rows |
| Contact data | to confirm at R7 close whether the request CSV carries contact email or phone, and for whom (only triage holders see them on screen, F36) |

## Risks to check at R7 close

- Neutralisation on every column of both exports, including custom field values and category answers.
- No request or work order outside the caller's sites in the file.
- The auditor's export of requests matches the auditor's on-screen scope (F35: auditors see all requests in scope via
  `audit.view`).

## Run 5 exports (parts, inventory and purchasing)

Run 5 exports follow the same pattern: one verb of its own (`inventory.export`, `purchasing.export`), the caller's site
scope and row-level security, every file written through `CsvText.Write` (a cell starting with `=`, `+`, `-`, `@`, tab or
carriage return gets one leading single quote), and ONE audit event with the filter and the row count, never the rows
(`inventory.export.created`, `purchasing.export.created`).

| Built in R1 to R3 | Verb | Notes |
|---|---|---|
| Negative stock overrides report CSV | `inventory.export` | `GET /inventory/reports/negative-overrides.csv` |
| Single purchase order CSV and the print view | `purchasing.order` (view) | prices and totals only for `purchasing.order` holders at the site; audit `kind` `csv_po` or `print`. The print view is HTML for the browser's own print command. There is no PDF |

R4 (contract; verify against code at Gate 4): CSV exports of parts, stock by part and bin, the ledger, count sheets and
calibration (`inventory.export`), and of vendors, purchase orders (one row per line), requisitions and receipts
(`purchasing.export`). Cost columns need the same cost gate as the screen; order prices need `purchasing.order`; vendor
contact email and phone need `purchasing.edit` as well; the vendor tax id is never exported. See
[run5-threat-model.md](run5-threat-model.md) sections 2, 4 and 7.
