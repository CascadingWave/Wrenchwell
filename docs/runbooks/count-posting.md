# Runbook: count sheets and posting a count

**Date:** 2026-11-08 (Run 5 close-out, CO-R5-3). **Status: R4 (contract; verify against code at Gate 4).** The counts code
was still being written when this page was written. The steps come from the R4 build contract (forks K230 to K232) and
must be re-read against the code at Gate 4. **Who:** holders of `inventory.count`. Requirement: INV-28.

## How a count works

1. **Plan.** A sheet is created for a storeroom and a tier (A monthly, B quarterly, C yearly by default; or an ad hoc
   sheet for chosen parts). The Worker job `InventoryCountPlanJob` plans the tier sheets at the start of each period,
   idempotent by (storeroom, tier, period). Holders of `inventory.count` at the site get the notice `inventory.count_due`.
2. **Count.** Start the sheet and enter the counted quantity per line. Tier sheets are **blind**: the counter never sees
   the system quantity, expected quantity or variance, on the sheet or after it is approved. "Enter 0 if the bin is empty."
3. **Submit.** The sheet goes to review.
4. **Review.** A person who holds `inventory.count` and counted no line sees the variances. A line over the variance
   threshold needs a recount, unless the approver waives it with a note. Approve, reject (with the lines to recount) or
   cancel. The approver cannot be a counter (409 `approver_is_counter`).
5. **Post.** Posting writes one `adjust` ledger row per non-zero variance with the reason "Count variance" and source
   count line. Variance is counted minus expected, where expected is the on hand now minus movements after the count time,
   so stock moved while counting is not double counted.

## Procedure for the person posting

1. Open Counts, the approved sheet, check the variance list and the totals.
2. Post. Posting is idempotent: a second click or retry does not post again.
3. Check the part ledger for the `adjust` rows (source count line) and the audit events `inventory.count.approved` and
   `inventory.count.posted`.

## If something is wrong

- **A posted count was wrong:** reverse the adjust rows ([stock-reconciliation.md](stock-reconciliation.md)) and count
  again. Never edit a posted sheet.
- **A sheet is stuck in Counting or Submitted:** cancel it with a reason and plan a new one; cancelled sheets stay on
  record.
- **The counter is the only person with the verb at a small site:** that is a configuration issue for an administrator;
  duty separation is not waived.
