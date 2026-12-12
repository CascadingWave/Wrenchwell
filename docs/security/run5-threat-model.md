# Run 5 - Threat model: parts, inventory and purchasing

**Date:** 2026-11-08 (round R4 docs, CO-R5-3). **Applies to:** the Run 5 build on branch `feature/20261107-wrenchwell-run5`
at the close of round R3 (`fbbc1eb`), re-read at Gate 4 against the R4 code and the Gate 4 fixes (2026-11-08). The rows
that were first written from the R4 build contract (counts, calibration, imports and exports, the nightly and daily jobs)
now describe the code as built. The Run 1 and Run 2
summary is [threat-model.md](threat-model.md), Run 3 is [run3-threat-model.md](run3-threat-model.md) and Run 4 is
[run4-threat-model.md](run4-threat-model.md). Their controls (row-level security, audit chain, retention guard, CSRF,
sessions, site scope) apply to every Run 5 table and route.

Every Run 5 table has a composite key `(org_id, id)` with a UUIDv7 id, a foreign key to `platform.organization`, row-level
security enabled and forced with the policy `ww_tenant_isolation`, and no DELETE grant for `ww_app` (a `tg_reject_delete`
and `tg_reject_truncate` trigger as well). There is no exception to the composite key: the projection `stock_balance` is
keyed `(org_id, id)` too (M059), with `(org_id, part_id, bin_id)` unique. The one table with a DELETE path is
`stock_reservation`, purge-supported through the retention engine only (section 11, M067). Migrations: M059 inventory
core, M060 inventory links, M061 inventory context, M062 vendors, M063 purchasing, M064 counts, M065 calibration, M066
value-list widenings, M067 Gate 4 fixes (`backend/src/Wrenchwell.Data/Migrations/Sql/`).

**Gate 4 re-read (2026-11-08, fixer F3).** The statements below were re-read against the code after the Gate 4 fix loop
(cse_r5_report.md, threat-model mismatches 1 to 19; rulings K250 to K259). Where a control is still partial, the row says
so under **Residual**.

STRIDE: **S**poofing, **T**ampering, **R**epudiation, **I**nformation disclosure, **D**enial of service, **E**levation
of privilege. Fork numbers (K186 to K240) point to `docs/requirements/run5-decision-register.md`. "RS" marks a ruling for
Owner: the conservative option was taken. These are AI-persona leans, not an expert or compliance sign-off, and nothing
here is a legal, audit or accounting opinion.

## 1. Stock quantity integrity and concurrency (INV-10, INV-11, INV-12, INV-15)

The stock ledger `app.stock_transaction` is append-only. The balance per part and bin, `app.stock_balance`, is a projection
written only by a database trigger. Code: `Wrenchwell.Modules.Inventory/StockLedger.cs`, `StockService.cs`,
`ReservationService.cs`, `TransferService.cs`; SQL in `M059_InventoryCore.sql`, `M061_InventoryContext.sql`.

| | Threat | Control as built | Evidence |
|---|---|---|---|
| T | A ledger row is edited or removed to change a quantity or cost | `ww_app` has SELECT and INSERT only on `stock_transaction`; triggers reject UPDATE (`platform.tg_reject_update`, SQLSTATE WW001 "UPDATE on app.stock_transaction is not permitted (append-only; supersede with a new row)"), DELETE and TRUNCATE. A mistake is fixed by a reversal: a new `adjust` row with `reverses_transaction_id`, never an edit (`inventory.stock.reversed`). A reversal is itself not reversible (409 `cannot_reverse_reversal`). The reverse endpoint takes only movements without a document (receive without PO, adjust, scrap); a row owned by a work order line, a transfer, a count line or an import batch answers 409 `reverse_through_document`, a receipt row 409 `use_return_to_vendor` (K258). What is still un-reversed of a row is checked inside the ledger under its advisory lock, so two concurrent reversals, or a transfer cancel after a reversal, cannot both post (409 `already_reversed`), and the database refuses a reversal beyond the remainder (`ck_stock_transaction_reversal_remaining`, M067) | M059; M067; `StockService.cs` (`ReverseAsync`); `StockLedger.cs`; `TransferService.cs` |
| T | A balance is changed directly | `ww_app` holds SELECT only on `stock_balance`. The only writer is `app.tg_stock_balance_apply`, an AFTER INSERT trigger on the ledger, `SECURITY DEFINER` owned by the migration role with a fixed `search_path`, in the same transaction as the ledger row. There is no code path and no endpoint that writes a balance. Never fix a balance with SQL (see the runbook [stock-reconciliation.md](../runbooks/stock-reconciliation.md)) | M059 section 9; `tg_stock_balance_apply` |
| T | Double issue of the last unit: two people issue the same stock at the same moment | Every movement posted through `StockLedger.PostAsync` takes the transaction advisory lock `pg_advisory_xact_lock(hashtextextended('inventory:<org>:<part>:<storeroom>', 0))` before it reads the balance, so two writers of one part in one storeroom serialize. Callers that compute a quantity from the balance before posting take the same lock first: the stock levels import (CSE-R5-24) and the reversal remainder check, which runs inside the ledger (CSE-R5-06). The trigger's upsert row lock is the second barrier. A bin close and a movement serialize on the bin row (the movement check reads it FOR SHARE, the close takes it FOR UPDATE; M067, CSE-R5-21) | `StockLedger.cs`; `StockLevelImport.cs`; M067 `tg_stock_transaction_check` |
| T | Negative stock | The service checks first and answers 409 `insufficient_stock` (with the bin on hand and the other bins), posting nothing. The trigger is the backstop: a movement that LOWERS stock below zero without a recorded override raises SQLSTATE `WW010` and the whole insert rolls back. A receipt or any other increase into a bin that is already negative is allowed, because it raises on hand (K259, CSE-R5-07; service and trigger agree) | `StockLedger.cs`; M067 `tg_stock_balance_apply` (`ck_stock_balance_on_hand`) |
| E | Overriding the negative-stock block | Off by default (`inventory.stock` `allow_negative_stock` false). Turning the rule on is a draft that another administrator approves (`PUT /inventory/settings` returns 202; `POST /inventory/settings/drafts/{id}/approve`; audit `inventory.settings.drafted` and `inventory.settings.approved`). Even with the rule on, a post needs `inventory.override` at the site and a reason; the row is marked `negative_override`, the extra audit event `inventory.stock.override` is written, and the "Negative stock overrides" report lists it. Without the permission the answer is 409 `override_not_permitted`; with the rule off, 409 `negative_stock_not_allowed` | `InventoryAdmin.cs`; `StockLedger.cs`; `GET /inventory/reports/negative-overrides` |
| T | A race on reserve: two work orders reserve the same available stock | Reserving takes the same advisory lock as the ledger (org, part, storeroom) and reserves at most the available quantity; the rest is a backorder on the line, never negative availability. An issue beyond the on hand minus OTHER lines' active reservations is refused 409 `reserved_for_other_orders` | `ReservationService.cs`; `StockLedger.cs` |
| T | A retried request posts twice | Every stock-changing route requires `X-Client-Operation-Id` (400 `operation_id_required` when missing). The ledger idempotency key is `<operation id>:<seq>`, unique per organization (`UNIQUE (org_id, idempotency_key)`). The same key replays the same answer (header `Idempotent-Replayed`); the same key with a different body is 422 | M059; `RequiresOperationId()` in `InventoryEndpoints.cs` |
| T | A transfer loses stock in transit | Ship posts `transfer_out` rows; receive posts `transfer_in` for the quantity received. Both storerooms' advisory locks are taken in ascending id order, and the lines of a multi-line post are posted in part order, so two transfers take their storeroom, ledger and part cost locks in the same order (CSE-R5-22). **Residual:** that ordering is proven only by reading; the concurrency case is a live check, not an automated test. A shortfall is recorded on the transfer line with its reason and needs `inventory.adjust` at the destination. Cancelling a shipped transfer posts compensating rows that reverse the `transfer_out` rows. In transit is derived from the transfer lines, never typed | `TransferService.cs`; runbook [stuck-in-transit-transfers.md](../runbooks/stuck-in-transit-transfers.md) |
| T | A part's identity changes after history exists | After the first ledger row, `part_number` and `base_unit_id` are frozen by a trigger (WW001, 409 `part_number_frozen_by_history`, `unit_frozen_by_history`). A part with stock cannot be retired (409 `part_has_stock`). Unit conversions are immutable except retire | M059 `tg_part_frozen_after_first_txn` |
| T | A closed work order's parts are changed | A sealed order's part lines are sealed. A decision on a sealed line goes into the append-only `app.part_line_review` row (a correction record), not into the line. Issue or return on a closed order is refused 409 `use_addendum` on the part-line routes, and the generic reverse endpoint can no longer reach a work order's ledger rows (409 `reverse_through_document`, K258, CSE-R5-01). A part is issued only from a storeroom at the order's site (409 `storeroom_other_site`, K251). Return after a cancel is allowed because unused parts must come back. Domain rule 5 holds: nothing in the parts path blocks the closing of finished work | M061; `WorkOrderPartLinesR2.cs`; `PartReviewService.cs` |
| D | A big import or sweep holds locks too long | Lock scope is one part in one storeroom, in a transaction; the sweeps run per organization and take their own lock (section 9) | `StockLedger.cs` |
| R | Who moved the stock | Every ledger row carries `actor_user_id` and `actor_kind` (human, import, rule, system, sync), source type and id, the work order and asset where there is one, and an audit event named by kind (`inventory.stock.received`, `.issued`, `.returned`, `.scrapped`, `.adjusted`, `.opened`, `.reversed`, `inventory.transfer.shipped` and `.received`) | `StockLedger.cs` (event selection) |

Known gaps (Tier 2, listed for Gate 4): the moving-average cost uses the on hand of all bins of the organization (fork
F-14); a shortfall on a transfer is a recorded loss on the line, not a ledger row at the destination.

## 2. Cost and price disclosure (INV-10, INV-22, INV-24, WOM-62)

| | Threat | Control as built | Evidence |
|---|---|---|---|
| I | A person without cost rights reads unit costs or the average cost | Cost properties are omitted from the response (the property is absent, not null) unless the caller holds `work_orders.view_costs`: part lists and detail, ledger rows, work order part lines and their line cost. Part cost lives in its own table `app.part_cost`, never in the part row. The reorder suggestions carry no cost columns | `PartService.cs`; `StockService.cs`; `WorkOrderPartLines.cs` |
| I | Prices on purchasing documents reach a person who may only view | One rule on every surface (K250, CSE-R5-12): purchase order and receipt prices (unit price, line amount, order totals, receipt prices) go only to holders of `purchasing.order` or `purchasing.approve` at the order's site, on the JSON views, the list, the print view, the single-order CSV and the R4 exports; the property is absent otherwise. Requisition estimates and totals go to the requester and to holders of `purchasing.create`, `purchasing.approve` or `purchasing.order` at the site, on the screens and in the requisitions export (CSE-R5-41: a row the caller may not see has an empty estimate; the column is left out when no row may be seen). A person with `purchasing.view` alone sees no price. The audit payload of a document export records whether prices were included | `PurchasingAccess.cs` (`SeesOrderPricesAsync`, `SeesRequisitionPricesAsync`); `PurchaseOrderDocuments.cs`; `PurchasingExports.cs` |
| I | Vendor price history is read widely | `app.part_price` is append-only and read through purchasing routes with the purchasing verbs | `PriceHistory.cs` |
| I | Parts cost on a work order or project roll-up shown to the wrong person | The project roll-up hides money without `view_costs`. Parts cost counts as known only when every used, issued or returned line has a cost and the order closed at or after the cutover instant (rule `inventory.costing` `parts_cost_cutover`); otherwise "Not available", never a partial figure presented as complete | R3 contract section 4 (RS11) |
| I | R4 exports leak cost columns | The parts, stock and ledger exports include cost columns only with `work_orders.view_costs` (the part service's gate); the purchase order and receipt exports carry prices per row only for `purchasing.order` or `purchasing.approve` at the row's site (K250). Every export reads only rows at the caller's view ∩ export sites, the count and calibration exports included (CSE-R5-40) | `InventoryExports.cs`; `PurchasingExports.cs`; `CountService.cs`; `CalibrationService.cs` |
| D | An export of a whole history exhausts the API's memory | Every Run 5 export counts its rows first and answers 422 `export_too_large` above rule `inventory.export` / `purchasing.export` `max_rows` (50000, orchestrator default to confirm), asking for a narrower filter; nothing is written (K253, CSE-R5-20). The calibration export is no longer silently cut at 2000 rows. **Residual:** below the cap the file is still built in memory (no streaming) | `InventoryExports.cs` (`InventoryExportCap`); `PurchasingExports.cs` |

## 3. PO approval and duty separation (INV-23, INV-24)

Requisitions go Draft, Submitted, then Approved, Rejected or Changed, then Ordered or Cancelled. Code:
`Wrenchwell.Modules.Purchasing/RequisitionApprovals.cs`, `RequisitionService.cs`, `PurchaseOrderService.cs`.

| | Threat | Control as built | Evidence |
|---|---|---|---|
| E | A person approves their own requisition | The server computes `decision.canDecide` and a `reasonCode` for the caller on every requisition view (`requester_cannot_approve`, `editor_cannot_approve`, `missing_approve_permission`, `needs_administer`, `not_submitted`); the approve route re-checks the same function (`EnsureCanDecideAsync`). Since K255 (CSE-R5-04, -09) the refused set is not only the requester: whoever drafted the requisition, last saved it (submit, resubmit, edit after approval), added, edited or removed a line, or changed it as an approver cannot decide it (409 `editor_cannot_approve`). Submitting still makes the submitter the requester (spec 5.1), but the person who drafted it stays in the refused set, so swapping the requester at submit no longer frees the drafter to approve. The screen only shows the server answer (the Approve button is disabled with "You raised this requisition"); the client never re-derives the rule | `RequisitionApprovals.cs` |
| E | Approval above the person's level | Approval needs `purchasing.approve` at the site; the amount level from rule data `purchasing.approval` (rows by category and amount; default none, approval always required) can require `administer`. Only rows with category "any" count the related requisitions (the larger of the own total and the own total plus the related ones); a category row compares the category subtotal of this requisition alone. The default rule set has no rows, so by default every requisition needs plain `purchasing.approve`. **Residual:** a split across category rows can stay under a category threshold | `RequisitionApprovals.cs` (`RequiredLevelAsync`) |
| T | Splitting a purchase into small requisitions | Detective control: other requisitions by the same requester and vendor (or both without a vendor and sharing a category) inside `split_window_hours` (24) are counted with their total. The approver must tick "I have seen the related requisitions" (`splitAcknowledged`, recorded on the decision). It warns; it does not block (ruling K15). **Residual (factual):** the check does not catch siblings with a different requester (collusion), a different vendor or a vendor versus no vendor, vendor-less siblings without a shared category (or with uncategorised lines), siblings outside ±`split_window_hours` of the submit time, or siblings in Draft, Rejected or Cancelled | `RequisitionApprovals.cs` (`SplitAsync`); K-entries R3 |
| T | A purchase order is raised above what was approved | PO approve and revise are refused 409 `exceeds_requisition_approval` above the approved total times (1 + `over_approval_tolerance_pct`, 0), and each line's unit price may not exceed its requisition line's approved estimate (K256). The PO approver must differ from the person who created the PO (409 `po_creator_cannot_approve`, K256). A recorded direct purchase stays within the approved quantity and estimate (409 `exceeds_requisition_approval`) and must use the requisition's vendor (409 `vendor_mismatch`) (K254). A PO cannot be cancelled once it has receipts (409 `po_has_receipts`). Revisions are append-only rows with before and after | `PurchaseOrderService.cs`; `purchase_order_revision` |
| R | The approval trail is lost | `app.requisition_decision` is append-only, with round, decider, amount, required level, split flag and the reason (required for reject and change). Audit events `purchasing.requisition.*` and `purchasing.order.*` | M063 |
| T | Duplicate approval click | The decision table is unique per (requisition, round, decider, decision), so an approve is idempotent | M063 |
| R | The PO "send" is read as proof that the vendor got it | Wrenchwell sends nothing to a vendor: no email, no PDF. "Record send" stores who, when, how (printed, handed over, emailed outside Wrenchwell) and a reference; a database check refuses a reference containing an at sign, so no address is stored. The screen says "Recorded as sent" | M063 `purchase_order_send_record`; `PurchaseOrderService.cs` |
| E | Deferred, listed for Gate 4 | The PO increase-approval sub-flow, the small-site duty-separation exception and the "possible duplicate" soft warning were not built (R3 contract section 0). A PO above the approved total is refused; the requester raises a new requisition | R3 contract |

## 4. Vendor contact data and the tax id (INV-22)

| | Threat | Control as built | Evidence |
|---|---|---|---|
| I | Vendor contact names, addresses or phone numbers reach logs or audit payloads | Contact email and phone are never written to an audit payload or a log line; audit records which fields changed (`kind`, `changed`), not values. Notices carry no vendor contact address. Same rule as [logging-and-pii.md](logging-and-pii.md) | `VendorService.cs`; `PurchasingNotices.cs` |
| I | The tax id is read or written by the wrong person | The tax id is stored in the vendor row, written and shown only with `purchasing.edit` on ALL sites (vendors are organization-wide; CSE-R5-30); without it a value in the body is refused (403). An omitted tax id keeps the stored one. The change is audited as "changed" without the value | `VendorService.cs` (`TaxIdAsync`) |
| I | R4 vendor export or import leaks contact data or the tax id | The vendors CSV includes contact email and phone only when the caller also holds `purchasing.edit` (at any site), and never the tax id. The vendor import creates active vendors only and takes the tax id write-only (`purchasing.edit` on all sites): the staged row values and the error file show it as "(hidden)", and a re-uploaded error file treats "(hidden)" as not given, never as a value (CSE-R5-17). **Residual:** the uploaded source file itself is kept by the import framework and can be downloaded by people who may see the batch (`GET /imports/{id}/source-file`), so a tax id typed into a vendors file stays readable there | `PurchasingExports.cs`; `VendorImport.cs`; `ImportService.cs` (`IImportRedactedColumns`) |
| I | An expired insurance certificate is overlooked | A vendor with an expired or missing certificate warns on submit, approve, PO create, PO approve, send and on recording a direct purchase (K254), and needs `insuranceOverrideReason` (422 `insurance_reason_required`); rule `purchasing.vendor` `block_expired_insurance` can make it a block (409 `vendor_insurance_expired`). Reminders at 30 and 7 days go through the existing reminder service, deduplicated per certificate and threshold; `purchasing.vendor.insurance_expired` is written once per certificate | `InsuranceReminders.cs`. This is a record-keeping aid, not a judgment that the insurance is valid |
| I | Certificate files readable by anyone | Certificates are stored through the file service (attachment type `vendor_insurance_certificate`) and served with the purchasing verbs | `VendorService.cs` |

## 5. Receiving tolerance and held receipts (INV-24)

Code: `ReceivingService.cs`. Tolerances are rule data `purchasing.receiving`: `over_receipt_tolerance_pct` 0 and
`price_variance_tolerance_pct` 0 (orchestrator defaults, to confirm).

| | Threat | Control as built | Evidence |
|---|---|---|---|
| T | Stock is received beyond the order, or at a different price, and posts silently | At 0 percent tolerance the quantity up to the open quantity is accepted; the excess becomes a separate Held line (`over_receipt`), and a price beyond tolerance holds the whole line (`price_variance`). A Held line posts nothing to the ledger | `ReceivingService.cs` |
| E | The receiver also approved the purchase, or approves their own held line | The receiver may be neither the requisition's requester nor its approver (409 `receiver_conflict`). A held line is approved or declined only with `purchasing.approve` by a person other than the receiver. Approval posts the ledger row then, and a price-held line is accepted only within what is still open on the order line at that moment (under the order lock; the excess answers 409 `held_exceeds_open_quantity`, CSE-R5-10). **Residual:** `receiver_conflict` covers the requisition's requester and approver, not the person who created or approved the purchase order (that person must already differ from the PO creator, K256). A direct purchase record (a purchase for one work order, no receipt) is exempt from `receiver_conflict` by decision K223 | `ReceivingService.cs` |
| T | Receipt posted twice (double click, retry, flaky network) | The receipt header `idempotency_key` (the operation id) is unique per organization. A retried receive returns the stored receipt only when the key, the order (or requisition) and the receiver all match, and only after the site visibility check; the same key with another order, requisition or person answers 422 `operation_id_reused` (CSE-R5-28). Accepted lines are frozen: a trigger refuses any change of an accepted or returned line | M063 `po_receipt`; `ReceivingService.cs` |
| T | Receiving against an order in the wrong state | Only Sent or Partially received orders receive: Draft or Approved is 409 `po_not_sent`, a receipt on a fully Received order (for example the second of two racing receipts) is recorded with every line held as over_receipt and posts nothing until another person decides (CSE-R5-29, the R3 race contract kept), Closed or Cancelled 409 `po_closed`. The PO row is locked for update during a receive | `ReceivingService.cs` |
| T | Return to vendor hides a loss | Return to vendor is a NEW receipt line of kind `return` with a compensating ledger row that reverses the receive row at its cost; 409 `insufficient_stock` when the stock is no longer there. Nothing is edited | `ReceivingService.cs` |
| R | A held receipt waits unseen | `purchasing.receipt.held` and a notice to approvers (`purchasing.receipt_held`). The Receiving list filters Held. Runbook [held-receipts.md](../runbooks/held-receipts.md) | `PurchasingNotices.cs` |

## 6. Tenant isolation of every new table (all of Run 5)

| | Threat | Control as built | Evidence |
|---|---|---|---|
| I | Organization A reads or changes organization B's parts, stock, vendors, orders or receipts | Row-level security ENABLE + FORCE with `ww_tenant_isolation` on every new table: unit of measure, part and its child tables, stock location, part storeroom setting, part cost, stock transaction, stock balance, stock reservation, alternates, suitability, attachments, transfers and transfer lines, part line review, vendors and child tables, part vendor, part price, requisitions, decisions, purchase orders, revisions, send records, receipts and lines, reorder heartbeat, count sheets and lines, calibration records and points. All composite foreign keys include `org_id`, so a row cannot point across organizations. The balance trigger runs as the definer role but only touches rows with `org_id = NEW.org_id` | M059 to M065; `R*IsolationTests` |
| I | A user outside a site reaches that site's storeroom or order | Site objects are checked in the service; a record outside the caller's sites (or in another organization) answers 404 with the same body as a record that does not exist, the part and bin labels included (CSE-R5-34). Exports read the caller's view ∩ export sites (CSE-R5-40); imports resolve storerooms only among the sites where the caller may import (and, for the parts import, also edit; CSE-R5-39) and word an out-of-site storeroom exactly like a missing one | `InventoryAccess.cs`; `PurchasingAccess.cs`; `InventoryAdmin.cs`; `InventoryImportSupport.cs` |
| E | A write route without a permission | Every route calls `.Requires(area, verb)`; organization-wide writes add `.OnAllSites()` or check all sites in the service: creating a catalogue part from the parts review queue needs `inventory.create` on all sites, checked in `PartReviewService` (CSE-R5-15). **Residual:** the verb `inventory.issue` exists in all four places but no route requires it; issuing to a work order needs `work_orders.execute` or `.edit` at the order's site plus `inventory.view` at the bin's site (CSE-R5-33). The new verbs (`inventory.receive`, `.issue`, `.adjust`, `.transfer`, `.count`, `.override`, `.import`, `.export`, `.administer`; `purchasing.view`, `.create`, `.edit`, `.approve`, `.order`, `.receive`, `.import`, `.export`, `.administer`) exist in all four places (code, system seed, upgrade areas, baseline) and in the SQL CHECK (M059) | `InventoryEndpoints.cs`; `PurchasingEndpoints.cs`; `AccessContracts.cs` |
| T | A hard delete | No DELETE grant and a reject trigger on every Run 5 table. The tenant-isolation tests list every Run 5 table with an isolation class and a negative control (CO-R5-1) | M059 to M063 |

## 7. CSV formula injection (INV-33 and every Run 5 CSV)

Every Run 5 CSV (the negative stock overrides report, the single purchase order CSV, and the R4 exports) is written
through `CsvText.Write` (`backend/src/Wrenchwell.SharedKernel/CsvText.cs`). A cell that starts with `=`, `+`, `-`, `@`,
a tab or a carriage return gets one leading single quote, so a spreadsheet shows it as text; the file also
carries a byte-order mark and CRLF line ends. A part description, vendor name, packing slip reference or note that begins
with a formula character is therefore stored as typed and exported neutralised. No Run 5 export writes its own CSV text.
Each export writes ONE audit event with the filter and the row count, never the rows (`inventory.export.created`,
`purchasing.export.created` with `kind` `print` or `csv_po` for the order documents). See [run3-exports.md](run3-exports.md).
The imports (parts, stock levels, vendors) neutralise every cell of the error file on the way out. A dry run keeps no
domain data: every row's writes run under a savepoint that is rolled back. It does keep the framework's own rows: the batch
row, the row results (`app.import_row_result` outcome and messages) and, when rows fail, a stored error file. The vendors
template's tax id is masked ("(hidden)") in the row values and the error file; a re-uploaded error file treats the mask as
"not given" (CSE-R5-17).

## 8. Reorder notices, drafts and the one-open-draft rule (INV-20)

| | Threat | Control as built | Evidence |
|---|---|---|---|
| E | The automatic reorder approves or orders something | The sweep only creates or grows a Draft requisition (source `reorder_draft`, actor kind system). It never submits, approves or orders and makes no outside call. A person must submit it, and the requester-cannot-approve rule applies to whoever submits | `ReorderService.cs`; `InventoryReorderJobs.cs` |
| D | A flood of drafts | A partial unique index allows one open auto draft per (site, preferred vendor). The sweep grows a line to the new suggestion and never shrinks a line a person edited. Manual drafting from the Reorder screen answers 409 `requisition_exists` and links the open draft | M063 (`WHERE source='reorder_draft' AND state='draft'`); `RequisitionDrafts.cs` |
| D | Notice flood | `inventory.low_stock` notices go to holders of `inventory.view` at the site who also hold `purchasing.create`, with the dedupe key `low_stock:{part}:{storeroom}:{date}`, where the date is the UTC date of the sweep (not the site's date), so once per UTC day per part and storeroom. The live code is `ReorderService` (the sweep); `PurchasingNotices.LowStockAsync` is not called (dead code, carried, CSE-R5-48) | `ReorderService.cs` (`SweepAsync`, `HoldersAsync`) |
| I | A notice carries data to the wrong person | Users only, filtered by site and verb; no vendor contact data in any notice. The storeroom notices (stock expiring, calibration due, reservation aged, transfer aged) and the count-due notice go only to people who hold the verb AND `inventory.view` at the site (CSE-R5-44) | `InventoryR4Support.cs` (`HoldersAsync`); `PurchasingNotices.cs` |

## 9. Scan code guessing across tenants (INV-08)

Part and bin labels carry `P-` and `B-` codes. `GET /inventory/scan/resolve?code=` and the phone page `/parts/p/:code`
resolve only inside the caller's organization (row-level security) and sites. An unknown code, a code of another
organization and a code at a site the caller cannot see all answer 404 with an identical body, so a guessed code reveals
nothing, including whether it exists elsewhere. The code is a short label, not a secret: it opens nothing the caller could
not already open by searching. Labels print through `POST /inventory/labels` (QR payload `/p/<code>`, Code 128, ZPL text);
no print record is kept. Code: `InventoryLabelService`.

## 10. Idempotent Worker jobs and per-organization locks

| | Threat | Control as built | Evidence |
|---|---|---|---|
| D | Two Worker instances run the reorder sweep for one organization | The sweep takes `pg_try_advisory_xact_lock(hashtextextended('inventory.reorder:<org>', 0))`; the instance that does not get it skips the organization. A heartbeat row in `app.reorder_heartbeat` (one per organization, `last_run_at`, `last_result` ok, failed or skipped, `drafts_created`) limits the sweep to every `sweep_minutes` (60) | `InventoryReorderJobs.cs`; M063 section 11; runbook [reorder-job.md](../runbooks/reorder-job.md) |
| D | A failing job stops the Worker | A failure is logged with the organization id and the error type only (no message, no data) and the cycle goes on | `InventoryReorderJobs.cs` |
| T | A job runs as a person | Jobs run as the system actor with source `job`; rows made by it carry actor kind `system` | `InventoryReorderJobs.cs` |
| D | The count plan job, the nightly balance check and the daily sweeps run twice or in parallel | Each takes a per-organization `pg_try_advisory_xact_lock` (`inventory.count_plan`, `inventory.balance_check`, `inventory.daily_sweep`; the balance check since CSE-R5-43); the worker that does not get it skips. The day's marker (a background job record) is written only after the work ran under that lock, in the same unit of work, so a failed or skipped run is retried the same day (CSE-R5-42). The count plan is idempotent by (storeroom, tier, period key); notices dedupe per sheet. The balance check never rewrites a balance; a mismatch notifies administrators (`inventory.balance_mismatch`). Reservation aging only sets `flagged_aged` and never releases a reservation; shelf-life and calibration reminders run in the existing reminder job with the same dedupe | `Wrenchwell.Modules.Inventory/InventoryR4Jobs.cs`; `Wrenchwell.Hosting/InventoryR4Jobs.cs`; K232, K235, K236 |

## 11. Retention of the new records (K239)

The ledger, reservations, requisitions and decisions, purchase orders and revisions, send records, receipts, price
history, count sheets and lines, and calibration records are business and audit evidence. None has a user delete action.
None can be hard deleted in SQL, with one exception: `stock_reservation` (below). They are never purged by default.

- Every Run 5 table is registered as a record type in `system-seed.json` (`record_types`), so a legal hold can be placed on
  any Run 5 record through the retention engine (F119 closed for Run 5). Purge is supported only for `stock_reservation`;
  every other Run 5 record type is never purged.
- `stock_reservation` can be purged 400 days after it was fulfilled or released (rule `inventory.retention`
  `reservation_days`), only through the retention engine: M067 (K252, CSE-R5-08) grants DELETE to `ww_app` on that table
  alone and routes every DELETE through `rules.tg_guard_retention_delete` (WW002 outside an approved purge of an eligible,
  unheld, expired record), the mechanism the earlier purgeable tables use. A reservation still named by a work order part
  line is never stamped for purge, so it is kept (the default after expiry is keep). **Residual:** the purge run itself is a
  live check (cse_r5_report.md "needs live check").
- Sealed calibration records (after approval) are frozen by a trigger and never purged. See
  [retention-and-legal-hold.md](retention-and-legal-hold.md).
- Count sheets and lines, once posted, and calibration records are not edited (no column of a posted sheet's lines changes,
  M067); a correction is a new record that names the one it corrects.

## 12. Secrets and egress

- Run 5 adds no secret, no key and no setting that holds a credential. Seeds (R4) take the existing dev password file; no
  password is committed.
- No outbound connection is added. Purchasing has no email or fax client: a PO is printed from the browser or exported as
  CSV and the send is recorded by hand. Mail (notices) goes through the existing outbox to the licensee's own SMTP server
  ([egress.md](egress.md)). No new library was added (licence register, Run 5 line).
- Logging follows [logging-and-pii.md](logging-and-pii.md): structured, no vendor contact data, no tax id, no cost values.
  Job failures log the organization id and the error type only. Gate 4 (CSE-R5-48) brought the pre-existing
  `OrganizationJobs` (background job and nightly records job) and the import draft expiry job into line: they logged the
  exception (message and stack) and now log the error type only. The exception message is still stored, truncated, in the
  job record's `failure_detail` for the job monitor (not a log).

## Known gaps and items for Gate 4 (Tier 2 unless the Orchestrator rules otherwise)

- Re-read at Gate 4: the record-type registration is in place (section 11); the residual risks are marked **Residual** in
  the rows above (split detection, category approval rows, transfer lock order proven by reading, the export memory below
  the cap, the stored vendors source file, `inventory.issue` not enforced, the receiver versus the PO approver).
- Cross-site transfers need `inventory.transfer` at the source and the destination (RS6); a person at only one end can
  start but not finish.
- Calibration and substitution are record-keeping aids. No sentence in this pack or in the screens claims that anything is
  compliant or certified.
- Tolerance, aging and cadence figures are orchestrator defaults, to confirm with a practitioner.
