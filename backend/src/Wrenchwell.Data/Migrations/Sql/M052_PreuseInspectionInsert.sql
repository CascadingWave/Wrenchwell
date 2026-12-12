-- M052 (Run 4 round R5c: two-person seal and the pre-use inspection instance; WOM-50 AC2, PMS-23 AC4; Developer forks K97, K98).
-- Additive only; M001-M051 are not edited (the inspection_instance state function is replaced here with CREATE OR REPLACE, the trigger
-- tg_a_inspection_instance_state itself is unchanged).
-- 1. app.tg_inspection_instance_state (CREATE OR REPLACE of the M051 function; every M051 UPDATE rule kept unchanged, including
--    passed -> sealed, which the K97 seal by a second person now uses). The INSERT rule gains one case (K98): a pre-use submission's
--    instance (source preuse_submission AND tier preuse) is inserted in its final state, sealed when every step passed or failed when a
--    step failed, in the submission's transaction. Every other non-entered instance still starts due or scheduled; an entered one is
--    sealed (ck_inspection_instance_entered). The M051 CHECKs still demand the performed block, the result, the recorder, the seal (who
--    and when) and the finding of that final state, and tg_inspection_sealed_freeze freezes the row from its first UPDATE on.
-- No table, column, index, grant or policy changes. Locks: none beyond the function replacement (no table rewrite, no scan).

CREATE OR REPLACE FUNCTION app.tg_inspection_instance_state() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF TG_OP = 'INSERT' THEN
    -- K98: the pre-use submission's instance is the operator's own record, inserted sealed (all pass) or failed (a step failed)
    IF NEW.source = 'preuse_submission' AND NEW.tier = 'preuse' AND NEW.state IN ('sealed','failed') THEN
      RETURN NEW;
    END IF;
    -- IS1 / retest: a generated item starts Due (or Scheduled when its order already is); 4.3: an entered one is Sealed (CHECK)
    IF NEW.source <> 'entered' AND NEW.state NOT IN ('due','scheduled') THEN
      RAISE EXCEPTION 'inspection %: a new instance starts Due, not %', NEW.number, NEW.state USING ERRCODE = 'WW001';
    END IF;
    RETURN NEW;
  END IF;
  -- IS9: the expired flag is set once; never changed, never cleared
  IF OLD.expired_at IS NOT NULL AND NEW.expired_at IS DISTINCT FROM OLD.expired_at THEN
    RAISE EXCEPTION 'inspection %: the expiry is recorded once and cannot change', OLD.number USING ERRCODE = 'WW001';
  END IF;
  IF NEW.state <> OLD.state AND (OLD.state || '>' || NEW.state) NOT IN (
       'due>scheduled','scheduled>due','due>performed','scheduled>performed','performed>passed','performed>failed','passed>sealed',
       -- the result submit writes the final state in one statement (IS4 + IS5 + IS6, or IS4 + IS7)
       'due>passed','due>failed','due>sealed','scheduled>passed','scheduled>failed','scheduled>sealed','performed>sealed') THEN
    RAISE EXCEPTION 'inspection %: % to % is not a permitted transition', OLD.number, OLD.state, NEW.state USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
