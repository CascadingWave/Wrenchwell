-- M240 (Run 14 round R4, kinds and causes of a clock correction; Functional Spec Refrigerant R4 sections 2.4 (M255), 2.6, 3.3, 4.2,
-- 4.3 and 4.8; REF-36, REF-40, REF-46; Addendum RC14, RC16). The spec's proposed number M255 is taken as M240 (RC16). Additive or
-- relaxing only: M001-M130 and M200-M239 are not edited. No new table, no data change (every existing row gets kind start through the
-- constant default and null elsewhere, which every new CHECK holds).
-- app.work_order_clock_correction (M046, M085; append-only, ww_app SELECT and INSERT only, tg_a_work_order_clock_correction_frozen) gains:
-- 1. kind text NOT NULL DEFAULT 'start' CHECK in (start, variant, start_record, second_input): what was corrected (start = the as-built
--    start correction; start_record = the restatement of the exceedance start record, case a; variant = the shutdown variant change;
--    second_input = the cap clock's second date).
-- 2. cause text NULL (1 to 200 characters, no whitespace; for example restatement:<row id>) and ux_work_order_clock_correction_cause
--    (org_id, clock_id, cause) WHERE cause IS NOT NULL: a cause is applied once per clock (idempotent apply, 23505).
-- 3. NO actor kind and NO relaxation of corrected_by (Developer ruling on RS 1, RC14, F1352): a correction of a clock's start or due is
--    always a person's audited act, so corrected_by stays NOT NULL with its app_user FK. The restatement job opens a review task; the
--    person who acts on it makes the correction (cause restatement:<row id> still makes the apply idempotent).
-- 4. old_variant, new_variant text NULL (in industrial_process_shutdown, or null for the normal length) and old_second_input_local_date,
--    new_second_input_local_date date NULL: both values of a variant or second-input correction, so both dates and both variants are kept
--    in typed columns (spec 3.3 "both dates kept"; a disclosed fork: the spec lists only kind and cause, the explanation jsonb still holds
--    the recomputed lines). ck_work_order_clock_correction_variant: the variant columns only on a variant correction, which changes the
--    variant; ck_work_order_clock_correction_second_input: a second-input correction carries its new date, and only it carries those dates.
-- The row stays append-only (the frozen trigger refuses every UPDATE; ADD COLUMN fires no trigger).
-- Locks: ADD COLUMN with a constant default or nullable (catalog only, no rewrite); each CHECK is added NOT
-- VALID and validated after (a scan without rewrite under SHARE UPDATE EXCLUSIVE); the partial unique index is empty at build.

-- ---------------------------------------------------------------- 1. kind
ALTER TABLE app.work_order_clock_correction ADD COLUMN kind text DEFAULT 'start' NOT NULL;
ALTER TABLE app.work_order_clock_correction ADD CONSTRAINT ck_work_order_clock_correction_kind CHECK (
  kind IN ('start','variant','start_record','second_input')) NOT VALID;
ALTER TABLE app.work_order_clock_correction VALIDATE CONSTRAINT ck_work_order_clock_correction_kind;

-- ---------------------------------------------------------------- 2. cause (idempotent apply)
ALTER TABLE app.work_order_clock_correction ADD COLUMN cause text;
ALTER TABLE app.work_order_clock_correction ADD CONSTRAINT ck_work_order_clock_correction_cause CHECK (
  cause IS NULL OR cause ~ '^\S{1,200}$') NOT VALID;
ALTER TABLE app.work_order_clock_correction VALIDATE CONSTRAINT ck_work_order_clock_correction_cause;
CREATE UNIQUE INDEX ux_work_order_clock_correction_cause ON app.work_order_clock_correction (org_id, clock_id, cause) WHERE cause IS NOT NULL;

-- ---------------------------------------------------------------- 4. both values of a variant or second-input correction
ALTER TABLE app.work_order_clock_correction ADD COLUMN old_variant text;
ALTER TABLE app.work_order_clock_correction ADD COLUMN new_variant text;
ALTER TABLE app.work_order_clock_correction ADD COLUMN old_second_input_local_date date;
ALTER TABLE app.work_order_clock_correction ADD COLUMN new_second_input_local_date date;
ALTER TABLE app.work_order_clock_correction ADD CONSTRAINT ck_work_order_clock_correction_variant CHECK (
  (old_variant IS NULL OR old_variant IN ('industrial_process_shutdown'))
  AND (new_variant IS NULL OR new_variant IN ('industrial_process_shutdown'))
  AND (kind = 'variant' OR (old_variant IS NULL AND new_variant IS NULL))
  AND (kind <> 'variant' OR old_variant IS DISTINCT FROM new_variant)) NOT VALID;
ALTER TABLE app.work_order_clock_correction VALIDATE CONSTRAINT ck_work_order_clock_correction_variant;
ALTER TABLE app.work_order_clock_correction ADD CONSTRAINT ck_work_order_clock_correction_second_input CHECK (
  (kind = 'second_input') = (new_second_input_local_date IS NOT NULL)
  AND (kind = 'second_input' OR old_second_input_local_date IS NULL)) NOT VALID;
ALTER TABLE app.work_order_clock_correction VALIDATE CONSTRAINT ck_work_order_clock_correction_second_input;
