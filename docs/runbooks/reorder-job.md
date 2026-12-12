# Runbook: the reorder job, its lock and its heartbeat

**Date:** 2026-11-08 (Run 5 close-out, CO-R5-3). **Applies to:** the Run 5 build. **Who:** the IT person who runs
Wrenchwell; an administrator for the in-app checks. Requirements: INV-20; code
`backend/src/Wrenchwell.Hosting/InventoryReorderJobs.cs`, `Wrenchwell.Modules.Inventory/ReorderService.cs`. Related:
[worker-catch-up.md](worker-catch-up.md).

## What it does

For each organization the Worker runs the reorder sweep (called from `OrganizationJobs`). At most every `sweep_minutes`
(rule data `inventory.reorder`, default 60) it computes the parts at or below their reorder point (available plus on
order plus in transit, against minimum and maximum, lead time and safety stock), then creates or grows **one open Draft
requisition per site and preferred vendor** (audit `inventory.reorder.drafted`) and sends the notice
`inventory.low_stock` to people who may act on it (deduplicated once per day per part and storeroom). It never submits,
approves or orders, and it makes no outside call. A person must submit the draft.

## The lock

The sweep takes a transaction-level advisory lock per organization,
`pg_try_advisory_xact_lock(hashtextextended('inventory.reorder:<organization id>', 0))`. If another Worker holds it, this
one skips the organization for this cycle. The lock is released at the end of the transaction, so a crashed Worker does
not leave it held. A second sweep never creates a second draft: the database allows one open auto draft per (site,
preferred vendor).

## The heartbeat

Each completed sweep writes one row per organization in `app.reorder_heartbeat`: `last_run_at`, `last_result` (`ok`,
`failed` or `skipped`), `failure_code`, `drafts_created`, `worker_instance`. The sweep runs again only when `last_run_at`
is older than `sweep_minutes`.

## Checks

1. **Is it running?** Read the heartbeat row for the organization (read-only, database name explicit). A `last_run_at`
   older than twice `sweep_minutes` while the Worker is healthy (`GET /healthz` on port 5401) needs a look. The PM sweep
   banner in the app shows the Worker as a whole ([worker-catch-up.md](worker-catch-up.md)).
2. **A failure** is logged by the Worker as "Inventory reorder job failed for organization {id} ({error type})" with no
   data. The Worker carries on with the other jobs. Fix the cause (database reachable, rule data present) and the next
   cycle recovers; there is nothing to replay because suggestions are computed fresh each time.
3. **No drafts although stock is low:** check that the part has Reorder on for that storeroom (not off), a minimum
   quantity, and a preferred vendor with the part linked; check that the open draft is not already holding the quantity
   (open requisition quantity counts as covered).
4. **Too many drafts:** an auto draft is one per site and vendor; several is correct for several vendors. Cancel drafts
   that are not wanted (reason required).

## Do not

- Do not clear the heartbeat to force a run; the Reorder screen's "Create requisition draft" is the manual path.
- Do not approve drafts on behalf of the requester; duty separation applies to whoever submits.
