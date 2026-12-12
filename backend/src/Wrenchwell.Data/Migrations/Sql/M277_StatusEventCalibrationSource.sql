-- M277 (Run 15 round R6, the calibration out-of-service source and the machine reason key; Functional Spec Pack D R6 sections 4.10 and 10
-- (proposed M307; section 1 says M306, SA27); FDA-28 (and R7's at_vendor, R6-RC11); Addendum PD26 (out of tolerance sets the instrument
-- out of service with reason out_of_calibration; "at vendor" = reason at_vendor), PD31; fork F1600 (the next free number)). Additive and
-- relaxing only: M001-M130 and M200-M276 are not edited (M125 and M219 stay frozen). No new table, no data change: every existing status
-- event keeps reason_key null and its source (the restated CHECKs keep every live value).
-- 1. asset_status_event_source_check is restated in full: the live list read from the database at build (M125 manual, work_order,
--    out_of_service, import, preuse, inspection, step_limit; M219 official_order; no later migration touched it) plus calibration (the
--    episode the approval of an out-of-tolerance calibration record sets through IOutOfServiceService.SetByCheckAsync).
-- 2. ck_asset_status_event_work_order (M219) is restated: a calibration row, like the other by-check and order-set sources, may name an
--    order or none (the approval passes none, spec 4.10 step 1); work_order and out_of_service rows keep their order; manual and import
--    rows still name none. fk_asset_status_event_work_order_asset still holds when an order is named.
-- 3. reason_key text NULL: the machine reason of an out-of-service episode (out_of_calibration here, at_vendor for R7's send-out), beside
--    the person's reason value or text (ck_asset_status_event_reason_needed unchanged). ck_asset_status_event_reason_key: the lower snake
--    case key form ^[a-z][a-z0-9_]{0,39}$ (spec section 10), and only on a row that moves the asset to out_of_service (the episode start;
--    the return gate reads the open episode's key). A pattern, not a closed list, as the spec defines it: a new machine reason is pack or
--    round data, never a CHECK swap of this large table.
-- 4. tg_immutable_keys of app.asset_status_event is re-created with reason_key (spec section 10: "the table's immutable-keys list gains
--    reason_key"); the M008 trigger named no column (id and org_id are always checked). The table is append-only already
--    (tg_reject_update, M008, refuses every UPDATE), so this adds a second guard, no behaviour change. tg_reject_update,
--    tg_guard_retention_delete, tg_reject_truncate, RLS (ENABLE and FORCE, ww_tenant_isolation, ww_bi_read) and the grants are unchanged.
--    No SECURITY DEFINER function.
-- Re-runnable: ADD COLUMN IF NOT EXISTS; each CHECK is dropped IF EXISTS before it is added; the trigger is dropped IF EXISTS before it is
-- created.
-- Locks: ADD COLUMN nullable without default is catalog only; each CHECK swap is a DROP then ADD NOT VALID (a short ACCESS EXCLUSIVE lock
-- on app.asset_status_event, no scan) then VALIDATE (a scan of every row without rewrite under SHARE UPDATE EXCLUSIVE: reads and inserts
-- are not blocked). asset_status_event is the append-only status history of every asset, the largest table touched (as M219 disclosed);
-- three VALIDATE scans. The trigger swap takes a short ACCESS EXCLUSIVE lock (no scan).

-- ---------------------------------------------------------------- 1. source calibration
ALTER TABLE app.asset_status_event DROP CONSTRAINT IF EXISTS asset_status_event_source_check;
ALTER TABLE app.asset_status_event ADD CONSTRAINT asset_status_event_source_check CHECK (
  source IS NULL OR source IN ('manual','work_order','out_of_service','import','preuse','inspection','step_limit','official_order','calibration')) NOT VALID;
ALTER TABLE app.asset_status_event VALIDATE CONSTRAINT asset_status_event_source_check;

-- ---------------------------------------------------------------- 2. a calibration episode needs no order
ALTER TABLE app.asset_status_event DROP CONSTRAINT IF EXISTS ck_asset_status_event_work_order;
ALTER TABLE app.asset_status_event ADD CONSTRAINT ck_asset_status_event_work_order CHECK (
  coalesce(source, '') IN ('preuse','inspection','step_limit','official_order','calibration')
  OR (coalesce(source, '') IN ('work_order','out_of_service')) = (work_order_id IS NOT NULL)) NOT VALID;
ALTER TABLE app.asset_status_event VALIDATE CONSTRAINT ck_asset_status_event_work_order;

-- ---------------------------------------------------------------- 3. reason_key
ALTER TABLE app.asset_status_event ADD COLUMN IF NOT EXISTS reason_key text;
ALTER TABLE app.asset_status_event DROP CONSTRAINT IF EXISTS ck_asset_status_event_reason_key;
ALTER TABLE app.asset_status_event ADD CONSTRAINT ck_asset_status_event_reason_key CHECK (
  reason_key IS NULL OR (reason_key ~ '^[a-z][a-z0-9_]{0,39}$' AND to_status = 'out_of_service')) NOT VALID;
ALTER TABLE app.asset_status_event VALIDATE CONSTRAINT ck_asset_status_event_reason_key;

-- ---------------------------------------------------------------- 4. immutable keys gain reason_key
DROP TRIGGER IF EXISTS tg_immutable_keys ON app.asset_status_event;
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.asset_status_event FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('reason_key');
