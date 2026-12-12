-- M050 (Run 4 round R4c, the two closing gaps: PMS-20 AC5 outlier flag on meter readings, fork K75; PMS-03 AC4 hard maximum
-- breach recorded on the cycle, fork K76; Functional Spec Preventive Maintenance v1 sections 5.2, 6.3 and 7.11). Additive only;
-- M001-M049 are not edited (the pm_cycle trigger function is replaced here with CREATE OR REPLACE, the trigger
-- tg_a_pm_cycle_frozen itself is unchanged).
-- 1. app.meter_reading.flags gains 'outlier' (K75: a new accepted reading whose rise from the previous counted reading is more
--    than meters.readings outlier_delta_factor times the average rise of the previous outlier_min_readings counted readings;
--    the numbers are rule data, never here). meter_reading_flags_check (the M009 inline CHECK) dropped and re-added under the
--    same name with every earlier value kept (decrease, conflict, future_time). An outlier is stored, not counted, and waits
--    for a reason exactly like decrease and conflict (the Meters resolve path writes a superseding row; readings are never
--    updated, tg_reject_update stands).
-- 2. app.pm_cycle.hard_max_breached_at timestamptz NULL (K76): when the PM sweep finds an open cycle whose hard_max_local_date
--    is before the site-local today, it records the instant once. The cycle stays open and the PM stays active; the escalation
--    continues per K49.
--    app.tg_pm_cycle_frozen (CREATE OR REPLACE of the M049 function; every M049 rule a to f kept unchanged) gains, on every
--    outcome, before rule b:
--    a2. hard_max_breached_at is set once: NULL -> a value only; once set it never changes and is never cleared (WW001).
--    On a final outcome the M049 freeze still applies to the column as to every other one (a cycle that is no longer open is
--    not marked breached afterwards).
-- Rule set meters.readings version 1 (K75) is seeded by SystemSeeder (system-seed.json), not here.
-- Locks: meter_reading is a Run 1 table that grows with every reading: the CHECK is re-added NOT VALID (ACCESS EXCLUSIVE for
-- the catalog change only, no scan) and then validated (SHARE UPDATE EXCLUSIVE, the scan does not block writes); flagged: the
-- validation reads every reading once. pm_cycle is a Run 4 table (small): a nullable column without default (catalog only).

-- ---------------------------------------------------------------- 1. meter_reading.flags: 'outlier'
ALTER TABLE app.meter_reading DROP CONSTRAINT meter_reading_flags_check;
ALTER TABLE app.meter_reading ADD CONSTRAINT meter_reading_flags_check CHECK (flags <@ ARRAY['decrease','conflict','future_time','outlier']::text[]) NOT VALID;
ALTER TABLE app.meter_reading VALIDATE CONSTRAINT meter_reading_flags_check;

-- ---------------------------------------------------------------- 2. pm_cycle.hard_max_breached_at (set once)
ALTER TABLE app.pm_cycle ADD COLUMN hard_max_breached_at timestamptz;

-- 6.3 + K47, K50, K53, K54, K76: the final-outcome freeze with its permitted exceptions (WW001). Fires first (name order).
CREATE OR REPLACE FUNCTION app.tg_pm_cycle_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  keep_cols text[] := ARRAY['row_version','updated_at','updated_by'];
  reopen_cols text[] := ARRAY['reopen_count','last_reopened_at'];
  correct_cols text[] := ARRAY['corrected_completed_local_date','corrections'];
  skip_cols text[] := ARRAY['outcome','cancel_cause','skip_state','skip_reason','skip_requested_by','skip_requested_at',
                            'skip_decided_by','skip_decided_at','skip_decision_reason'];
  old_n integer := jsonb_array_length(OLD.corrections);
  new_n integer := jsonb_array_length(NEW.corrections);
  reopened boolean;
BEGIN
  -- a. everywhere: the reopen count never goes down; the correction history is append-only, one element per UPDATE
  IF NEW.reopen_count < OLD.reopen_count THEN
    RAISE EXCEPTION 'PM cycle %: the reopen count cannot go back from % to %', OLD.id, OLD.reopen_count, NEW.reopen_count USING ERRCODE = 'WW001';
  END IF;
  IF new_n < old_n OR new_n > old_n + 1 THEN
    RAISE EXCEPTION 'PM cycle %: the correction history only grows, one correction at a time', OLD.id USING ERRCODE = 'WW001';
  END IF;
  FOR k IN 0 .. old_n - 1 LOOP
    IF (NEW.corrections -> k) IS DISTINCT FROM (OLD.corrections -> k) THEN
      RAISE EXCEPTION 'PM cycle %: an earlier correction cannot change', OLD.id USING ERRCODE = 'WW001';
    END IF;
  END LOOP;

  -- a2. K76, everywhere: the hard maximum breach is recorded once (NULL -> value); never changed, never cleared
  IF OLD.hard_max_breached_at IS NOT NULL AND NEW.hard_max_breached_at IS DISTINCT FROM OLD.hard_max_breached_at THEN
    RAISE EXCEPTION 'PM cycle %: the hard maximum breach is recorded once and cannot change', OLD.id USING ERRCODE = 'WW001';
  END IF;

  -- b. open: as M047
  IF OLD.outcome = 'open' THEN
    RETURN NEW;
  END IF;

  IF OLD.outcome = 'completed' THEN
    -- c. K47 reopen of a non-regulated completed cycle
    IF NEW.outcome = 'open' THEN
      IF OLD.regulated THEN
        RAISE EXCEPTION 'PM cycle % is regulated and completed: the completion stands', OLD.id USING ERRCODE = 'WW001';
      END IF;
      IF NEW.reopen_count <> OLD.reopen_count + 1 OR NEW.last_reopened_at IS NULL
         OR NEW.last_reopened_at IS NOT DISTINCT FROM OLD.last_reopened_at THEN
        RAISE EXCEPTION 'PM cycle %: a reopen counts the reopen and records its time', OLD.id USING ERRCODE = 'WW001';
      END IF;
      IF new_n <> old_n THEN
        RAISE EXCEPTION 'PM cycle %: a reopen does not record a correction', OLD.id USING ERRCODE = 'WW001';
      END IF;
      RETURN NEW;
    END IF;
    IF NEW.outcome <> 'completed' THEN
      RAISE EXCEPTION 'PM cycle %: completed to % is not a permitted transition', OLD.id, NEW.outcome USING ERRCODE = 'WW001';
    END IF;
    -- d. stays completed: only the reopen record (regulated) and the correction
    IF (to_jsonb(NEW) - keep_cols - reopen_cols - correct_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols - reopen_cols - correct_cols) THEN
      RAISE EXCEPTION 'PM cycle % is completed and cannot change', OLD.id USING ERRCODE = 'WW001';
    END IF;
    reopened := NEW.reopen_count IS DISTINCT FROM OLD.reopen_count OR NEW.last_reopened_at IS DISTINCT FROM OLD.last_reopened_at;
    IF reopened THEN
      IF NOT OLD.regulated THEN
        RAISE EXCEPTION 'PM cycle %: a non-regulated completed cycle is reopened by going back to open', OLD.id USING ERRCODE = 'WW001';
      END IF;
      IF NEW.reopen_count <> OLD.reopen_count + 1 OR NEW.last_reopened_at IS NULL THEN
        RAISE EXCEPTION 'PM cycle %: a reopen counts the reopen and records its time', OLD.id USING ERRCODE = 'WW001';
      END IF;
    END IF;
    IF NEW.corrected_completed_local_date IS DISTINCT FROM OLD.corrected_completed_local_date AND new_n <> old_n + 1 THEN
      RAISE EXCEPTION 'PM cycle %: a corrected completion date is recorded with its correction history', OLD.id USING ERRCODE = 'WW001';
    END IF;
    RETURN NEW;
  END IF;

  -- e. K53 skipped task group: a consolidated child cycle becomes skipped
  IF OLD.outcome = 'consolidated' AND NEW.outcome = 'skipped' THEN
    IF OLD.regulated OR OLD.consolidated_into_cycle_id IS NULL
       OR NEW.cancel_cause IS DISTINCT FROM 'skipped_group' OR NEW.skip_reason IS NULL THEN
      RAISE EXCEPTION 'PM cycle %: only a non-regulated consolidated child is skipped as a group, with its reason', OLD.id USING ERRCODE = 'WW001';
    END IF;
    IF (to_jsonb(NEW) - keep_cols - skip_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols - skip_cols) THEN
      RAISE EXCEPTION 'PM cycle %: a group skip writes the outcome, the cause and the skip only', OLD.id USING ERRCODE = 'WW001';
    END IF;
    RETURN NEW;
  END IF;

  -- f. every other final outcome (suspended_excluded included): frozen as M047
  IF (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols) THEN
    RAISE EXCEPTION 'PM cycle % is % and cannot change', OLD.id, OLD.outcome USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
