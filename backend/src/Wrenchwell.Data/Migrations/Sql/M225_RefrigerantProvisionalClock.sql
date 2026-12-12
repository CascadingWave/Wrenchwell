-- M225 (Run 14 round R1, Pack C HVAC and refrigerant foundation; Functional Spec Refrigerant R1 sections 2.3, 3.3 and 13; Addendum RR14,
-- RC6, RC16; rulings F1300, F1302). Additive only: M001-M130 and M200-M224 are not edited. No new table, no data change (existing rows get
-- provisional false and null state, which every new CHECK holds).
-- app.work_order_clock provisional state (REF-03, RR14): a provisional clock is a REAL review-task clock row (subject kind review_task,
-- template ref.provisional carrying pack_id and regulated), so ClockPackBlocker refuses a switch-off while it is open, with no new blocker.
-- 1. provisional boolean NOT NULL DEFAULT false: the clock was started provisional (true for life; written at instance insert by Work
--    DeadlineClocks, F1302; never changes afterwards, WW003).
-- 2. provisional_state text NULL CHECK in (provisional, converted, voided): the current state; set exactly on a provisional clock
--    (ck_work_order_clock_provisional_state: provisional = (provisional_state IS NOT NULL)). The voided outcome of RR14 is
--    provisional_state = 'voided'; a voided clock is closed through the existing close path (deadline_status closed, closed_reason_text the
--    decision reason), so no deadline_status widening is needed.
-- 3. provisional_decided_by uuid NULL (FK (org_id, provisional_decided_by) app.app_user, indexed where set), provisional_decided_at
--    timestamptz NULL (the DB clock), provisional_decision_reason text NULL (10 to 500 characters, trimmed): the person's decision. All three
--    are set exactly when the state is converted or voided (ck_work_order_clock_provisional_decision, null-safe).
-- 4. tg_a_work_order_clock_provisional_guard (BEFORE UPDATE, a SEPARATE trigger, the M218 tg_immutable_content_stamp precedent, so the M085
--    tg_immutable_keys list is NOT recreated and later rounds that edit that list are not in conflict; WW003): provisional never changes;
--    provisional_state moves only provisional -> converted or provisional -> voided, once; the decision columns never change once decided.
-- 5. ix_work_order_clock_provisional (org_id, site_id) WHERE provisional_state = 'provisional': the daily admin list.
-- The clock has no DELETE path (no DELETE grant, tg_reject_delete of M030), so a provisional clock cannot be silently deleted.
-- Locks: ADD COLUMN with a constant default or nullable (catalog only, no rewrite); each CHECK and the FK are added NOT VALID and validated
-- after (a scan without rewrite under SHARE UPDATE EXCLUSIVE); CREATE TRIGGER takes a short SHARE ROW EXCLUSIVE lock; the partial indexes
-- are built with a plain CREATE INDEX (a SHARE lock on app.work_order_clock for the scan, writes wait; every existing row is outside both
-- predicates, so the indexes are empty and the scan is the only cost). Flagged for Gate 3 as the one scan of a growing table.

-- ---------------------------------------------------------------- 1 to 3. columns and CHECKs
ALTER TABLE app.work_order_clock ADD COLUMN provisional boolean DEFAULT false NOT NULL;
ALTER TABLE app.work_order_clock ADD COLUMN provisional_state text;
ALTER TABLE app.work_order_clock ADD COLUMN provisional_decided_by uuid;
ALTER TABLE app.work_order_clock ADD COLUMN provisional_decided_at timestamptz;
ALTER TABLE app.work_order_clock ADD COLUMN provisional_decision_reason text;
ALTER TABLE app.work_order_clock ADD CONSTRAINT ck_work_order_clock_provisional_state_value CHECK (
  provisional_state IS NULL OR provisional_state IN ('provisional','converted','voided')) NOT VALID;
ALTER TABLE app.work_order_clock VALIDATE CONSTRAINT ck_work_order_clock_provisional_state_value;
ALTER TABLE app.work_order_clock ADD CONSTRAINT ck_work_order_clock_provisional_reason CHECK (
  provisional_decision_reason IS NULL OR char_length(btrim(provisional_decision_reason)) BETWEEN 10 AND 500) NOT VALID;
ALTER TABLE app.work_order_clock VALIDATE CONSTRAINT ck_work_order_clock_provisional_reason;
-- the state is set exactly on a provisional clock
ALTER TABLE app.work_order_clock ADD CONSTRAINT ck_work_order_clock_provisional_state CHECK (
  provisional = (provisional_state IS NOT NULL)) NOT VALID;
ALTER TABLE app.work_order_clock VALIDATE CONSTRAINT ck_work_order_clock_provisional_state;
-- a decided clock (converted or voided) carries the person, the time and the reason; an undecided or non-provisional clock carries none
-- (null-safe: a null state compares as not decided)
ALTER TABLE app.work_order_clock ADD CONSTRAINT ck_work_order_clock_provisional_decision CHECK (
  (coalesce(provisional_state IN ('converted','voided'), false))
  = (provisional_decided_by IS NOT NULL AND provisional_decided_at IS NOT NULL AND provisional_decision_reason IS NOT NULL)
  AND (provisional_decided_by IS NULL) = (provisional_decided_at IS NULL)
  AND (provisional_decided_by IS NULL) = (provisional_decision_reason IS NULL)) NOT VALID;
ALTER TABLE app.work_order_clock VALIDATE CONSTRAINT ck_work_order_clock_provisional_decision;
ALTER TABLE app.work_order_clock ADD CONSTRAINT fk_work_order_clock_provisional_decided_by FOREIGN KEY (org_id, provisional_decided_by)
  REFERENCES app.app_user (org_id, id) NOT VALID;
ALTER TABLE app.work_order_clock VALIDATE CONSTRAINT fk_work_order_clock_provisional_decided_by;
CREATE INDEX ix_work_order_clock_provisional_decided_by ON app.work_order_clock (org_id, provisional_decided_by) WHERE provisional_decided_by IS NOT NULL;

-- ---------------------------------------------------------------- 4. guard (WW003)
-- provisional never changes; the state moves provisional -> converted or provisional -> voided, once; a decision never changes
CREATE FUNCTION app.tg_work_order_clock_provisional_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.provisional IS DISTINCT FROM OLD.provisional THEN
    RAISE EXCEPTION 'the provisional flag of clock % never changes', OLD.id USING ERRCODE = 'WW003', CONSTRAINT = 'ck_work_order_clock_provisional_guard';
  END IF;
  IF NEW.provisional_state IS DISTINCT FROM OLD.provisional_state
     AND NOT (OLD.provisional_state = 'provisional' AND NEW.provisional_state IN ('converted','voided')) THEN
    RAISE EXCEPTION 'provisional clock % cannot move from % to %', OLD.id, coalesce(OLD.provisional_state, 'none'), coalesce(NEW.provisional_state, 'none')
      USING ERRCODE = 'WW003', CONSTRAINT = 'ck_work_order_clock_provisional_guard';
  END IF;
  IF OLD.provisional_state IN ('converted','voided') AND (
       NEW.provisional_decided_by IS DISTINCT FROM OLD.provisional_decided_by
       OR NEW.provisional_decided_at IS DISTINCT FROM OLD.provisional_decided_at
       OR NEW.provisional_decision_reason IS DISTINCT FROM OLD.provisional_decision_reason) THEN
    RAISE EXCEPTION 'the provisional decision of clock % is written once', OLD.id USING ERRCODE = 'WW003', CONSTRAINT = 'ck_work_order_clock_provisional_guard';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_work_order_clock_provisional_guard BEFORE UPDATE ON app.work_order_clock FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_clock_provisional_guard();

-- ---------------------------------------------------------------- 5. the daily list
CREATE INDEX ix_work_order_clock_provisional ON app.work_order_clock (org_id, site_id) WHERE provisional_state = 'provisional';
