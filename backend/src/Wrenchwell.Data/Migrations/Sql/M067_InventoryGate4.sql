-- M067 (Run 5 Gate 4 fixes, fixer F1: CSE-R5-06, -07, -08, -21, -26; Developer rulings K252, K258, K259). Additive only:
-- M001-M066 are not edited; three existing functions are replaced in place (CREATE OR REPLACE, same name, same signature, same
-- owner and grants), one table gains the retention-purge delete path. Nothing is deleted and no existing value is rewritten.
-- 1. app.tg_stock_balance_apply (K259, CSE-R5-07): the WW010 backstop refuses only a movement that LOWERS stock below zero
--    (NEW.quantity_base < 0); a receipt or any increase into a bin that is already negative is allowed (it raises on hand). The
--    service applies the same rule. Still SECURITY DEFINER with search_path pinned; EXECUTE stays revoked from PUBLIC.
-- 2. app.tg_stock_transaction_check (CSE-R5-21, -06): the bin row is read FOR SHARE, so a bin close (LocationService takes the
--    location row FOR UPDATE before its emptiness check) and a movement serialize: a movement in flight is waited for and counted,
--    a movement after the close sees the closed bin and is refused. A reversal may not undo more than what is still un-reversed
--    of its row (ck_stock_transaction_reversal_remaining); the service checks it first under the ledger's advisory lock (K258).
-- 3. app.stock_reservation (K252, CSE-R5-08): purge-supported (K239) through the retention engine exactly as the earlier
--    purgeable tables (M003 file_object, M035 requests): DELETE granted to ww_app and every DELETE goes through
--    rules.tg_guard_retention_delete (WW002 outside an approved purge of an eligible, unheld, expired record) instead of
--    platform.tg_reject_delete. No other Run 5 table becomes deletable. A reservation still named by a work order part line
--    (fk_work_order_part_line_reservation_id) is never stamped by the service, so it is kept (the default after expiry).
-- 4. app.tg_count_line_rules (CSE-R5-26): once the sheet is posted NO column of any of its lines changes (the service writes
--    every posting column while the sheet is still approved and posts the sheet last); the other rules of M064 are unchanged.
-- Locks: CREATE OR REPLACE FUNCTION takes no table lock; DROP / CREATE TRIGGER on app.stock_reservation takes a brief SHARE ROW
-- EXCLUSIVE lock (a small table).

-- ---------------------------------------------------------------- 1. the balance backstop (K259)
CREATE OR REPLACE FUNCTION app.tg_stock_balance_apply() RETURNS trigger
  LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, app, pg_temp AS $$
DECLARE new_on_hand numeric(18,4);
BEGIN
  INSERT INTO app.stock_balance AS b (org_id, id, part_id, bin_id, on_hand, created_by, updated_by)
  VALUES (NEW.org_id, uuidv7(), NEW.part_id, NEW.bin_id, NEW.quantity_base, NEW.actor_user_id, NEW.actor_user_id)
  ON CONFLICT (org_id, part_id, bin_id) DO UPDATE
    SET on_hand = b.on_hand + EXCLUDED.on_hand, row_version = b.row_version + 1, updated_by = EXCLUDED.updated_by
  RETURNING b.on_hand INTO new_on_hand;
  -- only a movement that lowers stock is refused below zero (an increase into a negative bin raises it)
  IF NEW.quantity_base < 0 AND new_on_hand < 0 AND NOT NEW.negative_override THEN
    RAISE EXCEPTION 'insufficient_stock'
      USING ERRCODE = 'WW010', CONSTRAINT = 'ck_stock_balance_on_hand',
            DETAIL = format('part %s, bin %s: on hand would be %s', NEW.part_id, NEW.bin_id, new_on_hand);
  END IF;
  RETURN NULL;
END $$;
REVOKE ALL ON FUNCTION app.tg_stock_balance_apply() FROM PUBLIC;

-- ---------------------------------------------------------------- 2. the ledger row check (CSE-R5-21, -06)
CREATE OR REPLACE FUNCTION app.tg_stock_transaction_check() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  b_kind text;
  b_status text;
  o_kind text;
  o_part uuid;
  o_bin uuid;
  o_qty numeric;
  o_reverses uuid;
  reversed numeric;
BEGIN
  -- FOR SHARE: a concurrent bin close (row FOR UPDATE) and this movement serialize
  SELECT l.kind, l.status INTO b_kind, b_status FROM app.stock_location l WHERE l.org_id = NEW.org_id AND l.id = NEW.bin_id FOR SHARE;
  -- a missing bin is the key's error (23503)
  IF FOUND AND (b_kind <> 'bin' OR b_status <> 'active') THEN
    RAISE EXCEPTION 'stock transaction %: stock is held in an active bin', NEW.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_stock_transaction_bin';
  END IF;
  IF NEW.reverses_transaction_id IS NOT NULL THEN
    SELECT t.part_id, t.bin_id, t.quantity_base, t.reverses_transaction_id INTO o_part, o_bin, o_qty, o_reverses
      FROM app.stock_transaction t WHERE t.org_id = NEW.org_id AND t.id = NEW.reverses_transaction_id;
    IF FOUND AND (o_reverses IS NOT NULL OR o_part <> NEW.part_id OR o_bin <> NEW.bin_id OR sign(o_qty) = sign(NEW.quantity_base)) THEN
      RAISE EXCEPTION 'stock transaction %: a reversal undoes a non-reversal row of the same part and bin', NEW.id
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_stock_transaction_reversal';
    END IF;
    IF FOUND THEN
      SELECT coalesce(sum(t.quantity_base), 0) INTO reversed
        FROM app.stock_transaction t WHERE t.org_id = NEW.org_id AND t.reverses_transaction_id = NEW.reverses_transaction_id;
      -- the reversals together never undo more than the row itself
      IF abs(reversed + NEW.quantity_base) > abs(o_qty) THEN
        RAISE EXCEPTION 'stock transaction %: the row is already reversed', NEW.id
          USING ERRCODE = 'WW001', CONSTRAINT = 'ck_stock_transaction_reversal_remaining';
      END IF;
    END IF;
  END IF;
  IF NEW.return_of_transaction_id IS NOT NULL THEN
    SELECT t.kind, t.part_id INTO o_kind, o_part
      FROM app.stock_transaction t WHERE t.org_id = NEW.org_id AND t.id = NEW.return_of_transaction_id;
    IF FOUND AND (o_kind <> 'issue' OR o_part <> NEW.part_id) THEN
      RAISE EXCEPTION 'stock transaction %: a return names an issue of the same part', NEW.id
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_stock_transaction_return';
    END IF;
  END IF;
  RETURN NEW;
END $$;

-- ---------------------------------------------------------------- 3. stock_reservation purge path (K252)
DROP TRIGGER tg_reject_delete ON app.stock_reservation;
CREATE TRIGGER tg_guard_retention_delete BEFORE DELETE ON app.stock_reservation FOR EACH ROW EXECUTE FUNCTION rules.tg_guard_retention_delete();
GRANT DELETE ON app.stock_reservation TO ww_app;

-- ---------------------------------------------------------------- 4. count lines of a posted sheet (CSE-R5-26)
CREATE OR REPLACE FUNCTION app.tg_count_line_rules() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  keep_cols text[] := ARRAY['row_version','updated_at','updated_by'];
  s_state text;
BEGIN
  SELECT s.state INTO s_state FROM app.count_sheet s WHERE s.org_id = NEW.org_id AND s.id = NEW.sheet_id FOR SHARE;
  -- a missing sheet is the key's error (23503)
  IF NOT FOUND THEN
    RETURN NEW;
  END IF;
  IF TG_OP = 'INSERT' THEN
    IF s_state NOT IN ('planned','in_progress','rejected') THEN
      RAISE EXCEPTION 'count line %: lines are added while the sheet is planned, in progress or rejected (recount)', NEW.id
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_count_line_insert';
    END IF;
    RETURN NEW;
  END IF;
  IF OLD.adjust_transaction_id IS NOT NULL AND (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols) THEN
    RAISE EXCEPTION 'count line % is posted and cannot change', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_count_line_posted';
  END IF;
  -- a cancelled or posted sheet is final: none of its lines changes (the posting columns are written while it is approved)
  IF s_state IN ('cancelled','posted') AND (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols) THEN
    RAISE EXCEPTION 'count line %: the sheet is %', OLD.id, s_state
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_count_line_final';
  END IF;
  IF (NEW.counted_quantity, NEW.counted_by, NEW.counted_at) IS DISTINCT FROM (OLD.counted_quantity, OLD.counted_by, OLD.counted_at)
     AND s_state <> 'in_progress' THEN
    RAISE EXCEPTION 'count line %: a count is entered while the sheet is in progress', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_count_line_counting';
  END IF;
  RETURN NEW;
END $$;
