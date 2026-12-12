-- M058 (Run 4 review fix round 1; orchestrator reviews at 8d553f6, brief dev_scratch\briefs\rf1_fixes.md). ONE file shared by the fix
-- builders: each appends its own section below. Additive only; M001-M057 are not edited (CHECKs are dropped and re-added). Nothing is deleted.

-- ================================================================ Builder 1 (work order lifecycle, PM cycles, deadline clocks)
-- B1.1 F2 (review finding 2): a generated PM order DECLINED from pending_approval cancels its open cycle through the same path as a cancel,
--      with cancel_cause 'order_declined' (PmCancelCauses.OrderDeclined). app.pm_cycle.cancel_cause gains that value in BOTH checks of M049:
--      the inline column check (pm_cycle_cancel_cause_check) and ck_pm_cycle_cancel_cause (a cancelled cycle only); every earlier value kept.
--      The frozen-cycle trigger (tg_pm_cycle_frozen, M050) is unchanged: the cause is written with the outcome while the cycle is open.
-- Locks: both CHECKs are re-added NOT VALID and then validated (SHARE UPDATE EXCLUSIVE during the scan of app.pm_cycle, writes continue).
-- F1 (return handled as a reopen) and F3 (cancel / decline close the open deadline clocks with closed_reason_text) need no schema change:
-- the M049 trigger already admits completed -> open with reopen_count + 1, and M046 admits status closed with a reason text.

-- ---------------------------------------------------------------- B1.1 pm_cycle.cancel_cause order_declined (F2)
ALTER TABLE app.pm_cycle DROP CONSTRAINT pm_cycle_cancel_cause_check;
ALTER TABLE app.pm_cycle ADD CONSTRAINT pm_cycle_cancel_cause_check
  CHECK (cancel_cause IS NULL OR cancel_cause IN ('order_cancelled','order_declined','retired_cancelled','retired_converted','skipped_group')) NOT VALID;
ALTER TABLE app.pm_cycle VALIDATE CONSTRAINT pm_cycle_cancel_cause_check;

ALTER TABLE app.pm_cycle DROP CONSTRAINT ck_pm_cycle_cancel_cause;
ALTER TABLE app.pm_cycle ADD CONSTRAINT ck_pm_cycle_cancel_cause CHECK (
  cancel_cause IS NULL
  OR (outcome = 'cancelled' AND cancel_cause IN ('order_cancelled','order_declined','retired_cancelled','retired_converted'))
  OR (outcome = 'skipped' AND cancel_cause = 'skipped_group')) NOT VALID;
ALTER TABLE app.pm_cycle VALIDATE CONSTRAINT ck_pm_cycle_cancel_cause;
