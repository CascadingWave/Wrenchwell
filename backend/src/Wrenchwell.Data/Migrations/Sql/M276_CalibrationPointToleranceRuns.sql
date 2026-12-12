-- M276 (Run 15 round R6, the calibration point tolerance mode and calculation runs; Functional Spec Pack D R6 sections 3.4, 3.5, 4.8 and
-- 10 (proposed M306); FDA-26, FDA-27; Addendum PD26 (the tolerance comparison is a calculation registry entry, deterministic, the formula
-- shown), PD31; fork F1600 (the next free number; SA27); rc_R6 R6-RC15 (exact limits, the old CHECK restated for non-mode rows),
-- R6-RC16 (the run's subject is the instrument asset; the point stores the run ids)). Additive and relaxing only: M001-M130 and
-- M200-M275 are not edited (M065 stays frozen). No new table, no data change: every existing point keeps tolerance_mode null and every
-- new column null (the plus and minus point, the built behaviour), so it is judged exactly as before.
-- 1. app.calibration_point gains (all nullable, no default):
--    tolerance_mode text (absolute | percent_of_reading | percent_of_span; null = the M065 plus and minus point);
--    tolerance_input numeric(18,6) (the value the person typed: absolute in the point's unit, or a percentage of at most 100 with at
--      most 4 decimals; never negative);
--    span_value numeric(18,6) (greater than 0; set exactly on a percent_of_span point);
--    found_limit, left_limit numeric(24,12) (the exact limit the run computed for the as-found and the as-left; 12 decimals is the finest
--      exact scale: 6 + 4 + 2);
--    found_run_id, left_run_id uuid (FK (org_id, id) to app.calc_run, append-only runs of tolerance_compare v1).
--    ck_calibration_point_tolerance_mode: the closed mode list. ck_calibration_point_tolerance_input: the input bounds above.
--    ck_calibration_point_mode_columns: a null-mode row carries none of the new columns; a mode row has tolerance_input, found_limit and
--      found_run_id, span_value exactly for percent_of_span, and (as_left_value IS NULL) = (left_run_id IS NULL) = (left_limit IS NULL).
--    ck_calibration_point_limit_definition: a mode row's limits equal the definition in force (spec 3.5 step 3, exact numeric):
--      absolute = tolerance_input; percent_of_reading = |reading| x tolerance_input / 100 (the reading judged: as-found for the found
--      limit, as-left for the left limit); percent_of_span = span_value x tolerance_input / 100. So the database re-checks the limit the
--      registry produced, not only the flag (a compliance figure is never computed differently from its definition).
--    ck_calibration_point_run_limits (new): a mode row's flags equal the exact comparison found_in_tolerance =
--      (abs(as_found_value - nominal_value) <= found_limit) and, with an as-left, left_in_tolerance = (abs(as_left_value - nominal_value)
--      <= left_limit) (inclusive, as the M065 BETWEEN). The nominal value is the reference of the comparison.
--    ck_calibration_point_display_copy: on a mode row tolerance_plus and tolerance_minus hold found_limit rounded half away from zero to 6
--      decimals (numeric round), the display copy for old readers.
-- 2. ck_calibration_point_found and ck_calibration_point_left (M065) are restated (DROP, ADD NOT VALID, VALIDATE: the M125 / M274
--    pattern): the plus-and-minus clause now applies to rows with tolerance_mode IS NULL; the null-pairing clause of the left check
--    ((as_left_value IS NULL) = (left_in_tolerance IS NULL)) stays unconditional. Relaxing only for mode rows (which the new checks above
--    judge instead); every existing row has tolerance_mode null and is judged exactly as before.
-- Unchanged: tg_a_calibration_point_rules (a point is written only while its record is a draft, WW001 calibration_sealed, so every new
-- column is sealed with the record), tg_immutable_keys (record_id, created_at, created_by), tg_bump_row_version, tg_reject_delete,
-- tg_reject_truncate, RLS (ENABLE and FORCE, ww_tenant_isolation) and the grants (SELECT, INSERT, UPDATE; no DELETE). The runs of a
-- replaced (soft-removed) point stay stored in app.calc_run (append-only). No SECURITY DEFINER function.
-- Re-runnable: ADD COLUMN IF NOT EXISTS; each CHECK and FK is dropped IF EXISTS before it is added; CREATE INDEX IF NOT EXISTS.
-- Locks: ADD COLUMN nullable without default is catalog only; each CHECK swap takes a short ACCESS EXCLUSIVE lock (DROP then ADD NOT
-- VALID), validated after under SHARE UPDATE EXCLUSIVE (a scan without rewrite); each CREATE INDEX takes SHARE on app.calibration_point
-- for the build (a few points per record).

-- ---------------------------------------------------------------- 1. columns
ALTER TABLE app.calibration_point ADD COLUMN IF NOT EXISTS tolerance_mode text;
ALTER TABLE app.calibration_point ADD COLUMN IF NOT EXISTS tolerance_input numeric(18,6);
ALTER TABLE app.calibration_point ADD COLUMN IF NOT EXISTS span_value numeric(18,6);
ALTER TABLE app.calibration_point ADD COLUMN IF NOT EXISTS found_limit numeric(24,12);
ALTER TABLE app.calibration_point ADD COLUMN IF NOT EXISTS left_limit numeric(24,12);
ALTER TABLE app.calibration_point ADD COLUMN IF NOT EXISTS found_run_id uuid;
ALTER TABLE app.calibration_point ADD COLUMN IF NOT EXISTS left_run_id uuid;

-- ---------------------------------------------------------------- 1a. new checks
ALTER TABLE app.calibration_point DROP CONSTRAINT IF EXISTS ck_calibration_point_tolerance_mode;
ALTER TABLE app.calibration_point ADD CONSTRAINT ck_calibration_point_tolerance_mode CHECK (
  tolerance_mode IS NULL OR tolerance_mode IN ('absolute','percent_of_reading','percent_of_span')) NOT VALID;
ALTER TABLE app.calibration_point VALIDATE CONSTRAINT ck_calibration_point_tolerance_mode;
ALTER TABLE app.calibration_point DROP CONSTRAINT IF EXISTS ck_calibration_point_tolerance_input;
ALTER TABLE app.calibration_point ADD CONSTRAINT ck_calibration_point_tolerance_input CHECK (
  (tolerance_input IS NULL OR tolerance_input >= 0)
  AND (span_value IS NULL OR span_value > 0)
  AND (found_limit IS NULL OR found_limit >= 0)
  AND (left_limit IS NULL OR left_limit >= 0)
  AND (tolerance_mode IS NULL OR tolerance_mode = 'absolute' OR tolerance_input IS NULL
       OR (tolerance_input <= 100 AND tolerance_input = round(tolerance_input, 4)))) NOT VALID;
ALTER TABLE app.calibration_point VALIDATE CONSTRAINT ck_calibration_point_tolerance_input;
ALTER TABLE app.calibration_point DROP CONSTRAINT IF EXISTS ck_calibration_point_mode_columns;
ALTER TABLE app.calibration_point ADD CONSTRAINT ck_calibration_point_mode_columns CHECK (
  (tolerance_mode IS NULL
     AND tolerance_input IS NULL AND span_value IS NULL AND found_limit IS NULL AND left_limit IS NULL
     AND found_run_id IS NULL AND left_run_id IS NULL)
  OR (tolerance_mode IS NOT NULL
     AND tolerance_input IS NOT NULL AND found_limit IS NOT NULL AND found_run_id IS NOT NULL
     AND (span_value IS NOT NULL) = (tolerance_mode = 'percent_of_span')
     AND (as_left_value IS NULL) = (left_run_id IS NULL)
     AND (left_run_id IS NULL) = (left_limit IS NULL))) NOT VALID;
ALTER TABLE app.calibration_point VALIDATE CONSTRAINT ck_calibration_point_mode_columns;
ALTER TABLE app.calibration_point DROP CONSTRAINT IF EXISTS ck_calibration_point_limit_definition;
ALTER TABLE app.calibration_point ADD CONSTRAINT ck_calibration_point_limit_definition CHECK (
  tolerance_mode IS NULL
  OR (tolerance_mode = 'absolute'
      AND found_limit = tolerance_input AND (left_limit IS NULL OR left_limit = tolerance_input))
  OR (tolerance_mode = 'percent_of_reading'
      AND found_limit = abs(as_found_value) * tolerance_input / 100
      AND (left_limit IS NULL OR left_limit = abs(as_left_value) * tolerance_input / 100))
  OR (tolerance_mode = 'percent_of_span'
      AND found_limit = span_value * tolerance_input / 100
      AND (left_limit IS NULL OR left_limit = span_value * tolerance_input / 100))) NOT VALID;
ALTER TABLE app.calibration_point VALIDATE CONSTRAINT ck_calibration_point_limit_definition;
ALTER TABLE app.calibration_point DROP CONSTRAINT IF EXISTS ck_calibration_point_run_limits;
ALTER TABLE app.calibration_point ADD CONSTRAINT ck_calibration_point_run_limits CHECK (
  tolerance_mode IS NULL
  OR (found_in_tolerance = (abs(as_found_value - nominal_value) <= found_limit)
      AND (as_left_value IS NULL OR left_in_tolerance = (abs(as_left_value - nominal_value) <= left_limit)))) NOT VALID;
ALTER TABLE app.calibration_point VALIDATE CONSTRAINT ck_calibration_point_run_limits;
ALTER TABLE app.calibration_point DROP CONSTRAINT IF EXISTS ck_calibration_point_display_copy;
ALTER TABLE app.calibration_point ADD CONSTRAINT ck_calibration_point_display_copy CHECK (
  tolerance_mode IS NULL
  OR (tolerance_plus = round(found_limit, 6) AND tolerance_minus = round(found_limit, 6))) NOT VALID;
ALTER TABLE app.calibration_point VALIDATE CONSTRAINT ck_calibration_point_display_copy;

-- ---------------------------------------------------------------- 1b. run foreign keys and their indexes
ALTER TABLE app.calibration_point DROP CONSTRAINT IF EXISTS fk_calibration_point_found_run_id;
ALTER TABLE app.calibration_point ADD CONSTRAINT fk_calibration_point_found_run_id
  FOREIGN KEY (org_id, found_run_id) REFERENCES app.calc_run (org_id, id) NOT VALID;
ALTER TABLE app.calibration_point VALIDATE CONSTRAINT fk_calibration_point_found_run_id;
ALTER TABLE app.calibration_point DROP CONSTRAINT IF EXISTS fk_calibration_point_left_run_id;
ALTER TABLE app.calibration_point ADD CONSTRAINT fk_calibration_point_left_run_id
  FOREIGN KEY (org_id, left_run_id) REFERENCES app.calc_run (org_id, id) NOT VALID;
ALTER TABLE app.calibration_point VALIDATE CONSTRAINT fk_calibration_point_left_run_id;
CREATE INDEX IF NOT EXISTS ix_calibration_point_found_run_id ON app.calibration_point (org_id, found_run_id) WHERE found_run_id IS NOT NULL;
CREATE INDEX IF NOT EXISTS ix_calibration_point_left_run_id ON app.calibration_point (org_id, left_run_id) WHERE left_run_id IS NOT NULL;

-- ---------------------------------------------------------------- 2. the M065 flag checks restated for null-mode rows
ALTER TABLE app.calibration_point DROP CONSTRAINT IF EXISTS ck_calibration_point_found;
ALTER TABLE app.calibration_point ADD CONSTRAINT ck_calibration_point_found CHECK (
  tolerance_mode IS NOT NULL
  OR found_in_tolerance = (as_found_value BETWEEN nominal_value - tolerance_minus AND nominal_value + tolerance_plus)) NOT VALID;
ALTER TABLE app.calibration_point VALIDATE CONSTRAINT ck_calibration_point_found;
ALTER TABLE app.calibration_point DROP CONSTRAINT IF EXISTS ck_calibration_point_left;
ALTER TABLE app.calibration_point ADD CONSTRAINT ck_calibration_point_left CHECK (
  (as_left_value IS NULL) = (left_in_tolerance IS NULL)
  AND (tolerance_mode IS NOT NULL OR as_left_value IS NULL
       OR left_in_tolerance = (as_left_value BETWEEN nominal_value - tolerance_minus AND nominal_value + tolerance_plus))) NOT VALID;
ALTER TABLE app.calibration_point VALIDATE CONSTRAINT ck_calibration_point_left;
