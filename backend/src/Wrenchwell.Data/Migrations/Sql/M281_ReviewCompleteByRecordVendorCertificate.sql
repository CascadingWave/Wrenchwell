-- M281 (Run 15 round R7, review completion by record and the vendor certificate of a calibration; Functional Spec Pack D R7 sections 3.1,
-- 3.5, 4.2, 4.6 and 10 (proposed M322); FDA-32, FDA-36; rc_R7 R7-RC13 (complete_by_record: the task completes from the signed
-- fda_record_review that names it, not from a signature of its subject), R7-RC15 (the certificate columns are added with IF NOT EXISTS so
-- R6 and R7 order never fails); Addendum PD26, PD27, PD31; forks F1600 (the next free number) and SA32 (certificate_date and
-- certificate_expiry are the VENDOR certificate of an external calibration; they are not the R6 standard_cert_expiry, the certificate of
-- the reference standard used, and the M065 standard_certificate_ref and certificate_file_id stay the certificate reference and file;
-- nothing is duplicated)). Additive only: M001-M130 and M200-M280 are not edited. No new table, no data change: every existing template
-- gets complete_by_record false (the built behaviour) and every existing calibration record keeps both dates null.
-- 1. app.review_task_template.complete_by_record boolean NOT NULL DEFAULT false (pack data key complete_by_record): a task of this
--    template is completed by the signed review record that names it (FoodReviewCompletion), never by the generic complete. Written by the
--    pack review loader. Not an immutable key (the renews_on_complete precedent, M122): a later pack content version may change it on an
--    active template; tg_review_task_template_guard (M086) already freezes a retired template whole row, the new column with it.
-- 2. app.calibration_record.certificate_date date NULL and certificate_expiry date NULL: the date and the expiry of the external vendor
--    calibration certificate (FDA-32, returned from the vendor). ck_calibration_record_certificate_dates: the expiry is not before the
--    certificate date when both are set (23514). Both are written while the record is a draft and are sealed at approval by
--    tg_calibration_record_sealed (M065, redefined by M275): its body compares the whole row less keep_cols, so the new columns are sealed
--    without a change to it (spec 3.5 "the trigger body is unchanged"). Not immutable keys: a draft may correct them (as every M275
--    column but record_kind, profile_code, profile_version and source_work_order_id).
-- Unchanged: every trigger of both tables, RLS (ENABLE and FORCE, ww_tenant_isolation) and the grants (SELECT, INSERT, UPDATE; no DELETE).
-- No index (neither column is a key or a filter: the dates are shown on the record; the due reminder stays next_due). No SECURITY DEFINER
-- function.
-- Re-runnable: ADD COLUMN IF NOT EXISTS; the CHECK is dropped IF EXISTS before it is added.
-- Locks: ADD COLUMN nullable without default, or with a constant default, is catalog only (no rewrite); the CHECK is added NOT VALID (short
-- ACCESS EXCLUSIVE, no scan) and validated after (a scan without rewrite under SHARE UPDATE EXCLUSIVE; a few records per instrument a year).

-- ---------------------------------------------------------------- 1. review_task_template.complete_by_record
ALTER TABLE app.review_task_template ADD COLUMN IF NOT EXISTS complete_by_record boolean NOT NULL DEFAULT false;

-- ---------------------------------------------------------------- 2. calibration_record vendor certificate
ALTER TABLE app.calibration_record ADD COLUMN IF NOT EXISTS certificate_date date;
ALTER TABLE app.calibration_record ADD COLUMN IF NOT EXISTS certificate_expiry date;
ALTER TABLE app.calibration_record DROP CONSTRAINT IF EXISTS ck_calibration_record_certificate_dates;
ALTER TABLE app.calibration_record ADD CONSTRAINT ck_calibration_record_certificate_dates CHECK (
  certificate_date IS NULL OR certificate_expiry IS NULL OR certificate_expiry >= certificate_date) NOT VALID;
ALTER TABLE app.calibration_record VALIDATE CONSTRAINT ck_calibration_record_certificate_dates;
