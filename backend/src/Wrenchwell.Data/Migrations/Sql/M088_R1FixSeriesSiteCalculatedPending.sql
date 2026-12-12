-- M088 (Run 9 R1-FIX, orchestrator review items F6/S2 and CR7). Additive or widening only: M001-M087 are not edited; no existing value is
-- rewritten; no stored calculation result needs a migration (F7 changes how within_tolerance of difference_from_reference v1 is computed
-- for new runs; stored runs keep their stored results and hashes, and a replay of an older run reports match false only where the rounded
-- and the exact difference fall on different sides of the tolerance).
-- 1. F6 / S2: a calculation series is identified by (calculation, site, series key); the series read filters on site_id, so a new index
--    (org_id, calculation_name, site_id, series_key, occurred_at) WHERE series_key IS NOT NULL serves it. ix_calc_run_series is kept.
-- 2. CR7: app.tg_work_order_step_guard keeps "a recorded result never returns to pending" for every step type except 'calculated': a
--    calculated step's value is derived from its source steps, so when a source is revised to a result without a reading (skipped) the
--    step returns to pending (value, out_of_tolerance and run id cleared by the service, audited checklists.step.revised with the old
--    values). The follow-up rule is unchanged. Same function name, same trigger (CREATE OR REPLACE).
-- Locks: SHARE on app.calc_run while the index builds (the table is new in Run 9 and small); the function replace takes no table lock.

-- ---------------------------------------------------------------- 1. series per site (F6 / S2)
CREATE INDEX ix_calc_run_series_site ON app.calc_run (org_id, calculation_name, site_id, series_key, occurred_at) WHERE series_key IS NOT NULL;

-- ---------------------------------------------------------------- 2. a calculated step may return to pending (CR7)
CREATE OR REPLACE FUNCTION app.tg_work_order_step_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.result <> 'pending' AND NEW.result = 'pending' AND NEW.step_type <> 'calculated' THEN
    RAISE EXCEPTION 'work order step % has a result and cannot return to pending (revise it)', OLD.id USING ERRCODE = 'WW001';
  END IF;
  IF OLD.follow_up_work_order_id IS NOT NULL AND NEW.follow_up_work_order_id IS DISTINCT FROM OLD.follow_up_work_order_id THEN
    RAISE EXCEPTION 'the follow-up work order of step % is set and cannot change', OLD.id USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
