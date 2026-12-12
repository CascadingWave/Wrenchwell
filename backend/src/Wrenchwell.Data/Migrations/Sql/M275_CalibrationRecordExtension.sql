-- M275 (Run 15 round R6, the calibration record extension; Functional Spec Pack D R6 sections 3.3, 4.7, 4.8 and 10 (proposed M305);
-- FDA-25, FDA-26, FDA-28; Addendum PD26 (extend the core record additively, never fork it), PD31; forks F1600 (the next free number;
-- the spec's section 1 and section 10 numbers disagree, SA27) and SA32 (the M065 standard_used, standard_certificate_ref,
-- certificate_file_id, next_due and corrects_record_id are reused, never duplicated); rc_R6 R6-RC1 (no recorded_at column: created_at,
-- the DB clock and immutable, is the recorded-at), R6-RC6 (a correction stays a superseding record naming corrects_record_id, both stay
-- visible). Additive and relaxing only: M001-M130 and M200-M274 are not edited (M065 stays frozen). No new table, no data change: every
-- existing record gets record_kind calibration and late_entry false and keeps every other new column null (the built behaviour).
-- 1. app.calibration_record gains (all nullable or with a constant default):
--    record_kind text NOT NULL DEFAULT 'calibration' (calibration | accuracy_check; FDA-26 "an accuracy check is a second record kind with
--      the same fields"; ck_calibration_record_record_kind);
--    occurred_at timestamptz (the instant the work was done; never after the approval instant, ck_calibration_record_occurred_at; the
--      future-skew rule and the derived site-local performed_on are the service's: a CHECK cannot read the site zone);
--    late_entry boolean NOT NULL DEFAULT false and late_reason text (3 to 500): a reason only on a late record, and an approved late record
--      has one (ck_calibration_record_late; the late margin is the service's rule value workorders.late_margin_minutes);
--    procedure_document_revision_id uuid (FK (org_id, id) to app.document_revision, the immutable revision of the written method) and
--      procedure_text text (1 to 300, a free reference when the method lives outside the product);
--    standard_asset_id uuid (FK (org_id, id) to app.asset; that it is a measuring instrument is the service's 422) and
--      standard_cert_expiry date (stored only; the expired-standard warning is FDA-30, R9);
--    environment_text text (1 to 300); adjustment_made boolean (the explicit "adjusted: yes or no"; its agreement with the points is the
--      service's 422 adjustment_mismatch);
--    correction_reason text (3 to 500), only on a correction (ck_calibration_record_correction_reason: corrects_record_id is set);
--    source_work_order_id uuid (FK (org_id, id) to app.work_order: the calibration job);
--    pm_cycle_id uuid (FK (org_id, id) to app.pm_cycle): set once in the approving transaction by the PM completion; only on an approved
--      record that is not a fail (ck_calibration_record_pm_cycle); one record completes one cycle (ux_calibration_record_pm_cycle);
--    profile_code text (1 to 120) and profile_version text (1 to 40): the calibration profile applied at first save, both or neither
--      (ck_calibration_record_profile).
--    Indexes: one on every new foreign key (the pm_cycle unique index serves its key) and ix_calibration_record_kind_approved for the
--    latest approved record per instrument PER KIND (the status function and the reminder job, spec 4.7 item 5).
-- 2. tg_calibration_record_sealed (M065) is redefined by CREATE OR REPLACE FUNCTION (the trigger is unchanged): keep_cols gains
--    pm_cycle_id with the same once-from-null rule as follow_up_work_order_id; every other new column is sealed with the record (WW001
--    calibration_sealed). The M065 body is otherwise restated unchanged.
-- 3. tg_immutable_keys of app.calibration_record is re-created with the FULL M065 list (number, asset_id, corrects_record_id, created_at,
--    created_by) plus record_kind, profile_code, profile_version and source_work_order_id (9 in all; WW003). Every earlier column stays
--    immutable. tg_a_calibration_record_sealed, tg_b_calibration_record_rules, tg_bump_row_version, tg_reject_delete and
--    tg_reject_truncate are unchanged; RLS (ENABLE and FORCE, ww_tenant_isolation) and the grants (SELECT, INSERT, UPDATE; no DELETE)
--    are unchanged. No SECURITY DEFINER function.
-- Re-runnable: ADD COLUMN IF NOT EXISTS; each CHECK and FK is dropped IF EXISTS before it is added; CREATE INDEX IF NOT EXISTS; CREATE OR
-- REPLACE FUNCTION; the trigger is dropped IF EXISTS before it is created.
-- Locks: ADD COLUMN nullable, or with a constant default, is catalog only (no rewrite); each CHECK and FK is added NOT VALID (a short
-- ACCESS EXCLUSIVE / SHARE ROW EXCLUSIVE lock, no scan) and validated after (a scan without rewrite under SHARE UPDATE EXCLUSIVE); each
-- CREATE INDEX takes SHARE on app.calibration_record for the build (a few records per instrument per year); the trigger swap takes a
-- short ACCESS EXCLUSIVE lock (no scan).

-- ---------------------------------------------------------------- 1. columns
ALTER TABLE app.calibration_record ADD COLUMN IF NOT EXISTS record_kind text NOT NULL DEFAULT 'calibration';
ALTER TABLE app.calibration_record ADD COLUMN IF NOT EXISTS occurred_at timestamptz;
ALTER TABLE app.calibration_record ADD COLUMN IF NOT EXISTS late_entry boolean NOT NULL DEFAULT false;
ALTER TABLE app.calibration_record ADD COLUMN IF NOT EXISTS late_reason text;
ALTER TABLE app.calibration_record ADD COLUMN IF NOT EXISTS procedure_document_revision_id uuid;
ALTER TABLE app.calibration_record ADD COLUMN IF NOT EXISTS procedure_text text;
ALTER TABLE app.calibration_record ADD COLUMN IF NOT EXISTS standard_asset_id uuid;
ALTER TABLE app.calibration_record ADD COLUMN IF NOT EXISTS standard_cert_expiry date;
ALTER TABLE app.calibration_record ADD COLUMN IF NOT EXISTS environment_text text;
ALTER TABLE app.calibration_record ADD COLUMN IF NOT EXISTS adjustment_made boolean;
ALTER TABLE app.calibration_record ADD COLUMN IF NOT EXISTS correction_reason text;
ALTER TABLE app.calibration_record ADD COLUMN IF NOT EXISTS source_work_order_id uuid;
ALTER TABLE app.calibration_record ADD COLUMN IF NOT EXISTS pm_cycle_id uuid;
ALTER TABLE app.calibration_record ADD COLUMN IF NOT EXISTS profile_code text;
ALTER TABLE app.calibration_record ADD COLUMN IF NOT EXISTS profile_version text;

-- ---------------------------------------------------------------- 1a. checks
-- the record kind (FDA-26)
ALTER TABLE app.calibration_record DROP CONSTRAINT IF EXISTS ck_calibration_record_record_kind;
ALTER TABLE app.calibration_record ADD CONSTRAINT ck_calibration_record_record_kind CHECK (
  record_kind IN ('calibration','accuracy_check')) NOT VALID;
ALTER TABLE app.calibration_record VALIDATE CONSTRAINT ck_calibration_record_record_kind;
-- the work was done no later than the record was approved (a record is never approved before the work it records)
ALTER TABLE app.calibration_record DROP CONSTRAINT IF EXISTS ck_calibration_record_occurred_at;
ALTER TABLE app.calibration_record ADD CONSTRAINT ck_calibration_record_occurred_at CHECK (
  occurred_at IS NULL OR approved_at IS NULL OR occurred_at <= approved_at) NOT VALID;
ALTER TABLE app.calibration_record VALIDATE CONSTRAINT ck_calibration_record_occurred_at;
-- a late reason only on a late record; an approved late record has its reason (422 late_reason_required)
ALTER TABLE app.calibration_record DROP CONSTRAINT IF EXISTS ck_calibration_record_late;
ALTER TABLE app.calibration_record ADD CONSTRAINT ck_calibration_record_late CHECK (
  (late_reason IS NULL OR char_length(btrim(late_reason)) BETWEEN 3 AND 500)
  AND (late_entry OR late_reason IS NULL)
  AND (state = 'draft' OR NOT late_entry OR late_reason IS NOT NULL)) NOT VALID;
ALTER TABLE app.calibration_record VALIDATE CONSTRAINT ck_calibration_record_late;
ALTER TABLE app.calibration_record DROP CONSTRAINT IF EXISTS ck_calibration_record_procedure_text;
ALTER TABLE app.calibration_record ADD CONSTRAINT ck_calibration_record_procedure_text CHECK (
  procedure_text IS NULL OR char_length(btrim(procedure_text)) BETWEEN 1 AND 300) NOT VALID;
ALTER TABLE app.calibration_record VALIDATE CONSTRAINT ck_calibration_record_procedure_text;
ALTER TABLE app.calibration_record DROP CONSTRAINT IF EXISTS ck_calibration_record_environment_text;
ALTER TABLE app.calibration_record ADD CONSTRAINT ck_calibration_record_environment_text CHECK (
  environment_text IS NULL OR char_length(btrim(environment_text)) BETWEEN 1 AND 300) NOT VALID;
ALTER TABLE app.calibration_record VALIDATE CONSTRAINT ck_calibration_record_environment_text;
-- a correction reason belongs to a correction (a superseding record naming corrects_record_id; both stay visible, R6-RC6)
ALTER TABLE app.calibration_record DROP CONSTRAINT IF EXISTS ck_calibration_record_correction_reason;
ALTER TABLE app.calibration_record ADD CONSTRAINT ck_calibration_record_correction_reason CHECK (
  correction_reason IS NULL OR (corrects_record_id IS NOT NULL AND char_length(btrim(correction_reason)) BETWEEN 3 AND 500)) NOT VALID;
ALTER TABLE app.calibration_record VALIDATE CONSTRAINT ck_calibration_record_correction_reason;
-- the PM cycle completed by this record: an approved pass or adjusted record only (a fail completes nothing, spec 4.7 item 4)
ALTER TABLE app.calibration_record DROP CONSTRAINT IF EXISTS ck_calibration_record_pm_cycle;
ALTER TABLE app.calibration_record ADD CONSTRAINT ck_calibration_record_pm_cycle CHECK (
  pm_cycle_id IS NULL OR (state = 'approved' AND result <> 'fail')) NOT VALID;
ALTER TABLE app.calibration_record VALIDATE CONSTRAINT ck_calibration_record_pm_cycle;
-- the profile applied at first save: code and content version together
ALTER TABLE app.calibration_record DROP CONSTRAINT IF EXISTS ck_calibration_record_profile;
ALTER TABLE app.calibration_record ADD CONSTRAINT ck_calibration_record_profile CHECK (
  (profile_code IS NULL) = (profile_version IS NULL)
  AND (profile_code IS NULL OR char_length(profile_code) BETWEEN 1 AND 120)
  AND (profile_version IS NULL OR char_length(profile_version) BETWEEN 1 AND 40)) NOT VALID;
ALTER TABLE app.calibration_record VALIDATE CONSTRAINT ck_calibration_record_profile;

-- ---------------------------------------------------------------- 1b. foreign keys (composite with org_id: a forged id cannot cross a tenant)
ALTER TABLE app.calibration_record DROP CONSTRAINT IF EXISTS fk_calibration_record_procedure_document_revision_id;
ALTER TABLE app.calibration_record ADD CONSTRAINT fk_calibration_record_procedure_document_revision_id
  FOREIGN KEY (org_id, procedure_document_revision_id) REFERENCES app.document_revision (org_id, id) NOT VALID;
ALTER TABLE app.calibration_record VALIDATE CONSTRAINT fk_calibration_record_procedure_document_revision_id;
ALTER TABLE app.calibration_record DROP CONSTRAINT IF EXISTS fk_calibration_record_standard_asset_id;
ALTER TABLE app.calibration_record ADD CONSTRAINT fk_calibration_record_standard_asset_id
  FOREIGN KEY (org_id, standard_asset_id) REFERENCES app.asset (org_id, id) NOT VALID;
ALTER TABLE app.calibration_record VALIDATE CONSTRAINT fk_calibration_record_standard_asset_id;
ALTER TABLE app.calibration_record DROP CONSTRAINT IF EXISTS fk_calibration_record_source_work_order_id;
ALTER TABLE app.calibration_record ADD CONSTRAINT fk_calibration_record_source_work_order_id
  FOREIGN KEY (org_id, source_work_order_id) REFERENCES app.work_order (org_id, id) NOT VALID;
ALTER TABLE app.calibration_record VALIDATE CONSTRAINT fk_calibration_record_source_work_order_id;
ALTER TABLE app.calibration_record DROP CONSTRAINT IF EXISTS fk_calibration_record_pm_cycle_id;
ALTER TABLE app.calibration_record ADD CONSTRAINT fk_calibration_record_pm_cycle_id
  FOREIGN KEY (org_id, pm_cycle_id) REFERENCES app.pm_cycle (org_id, id) NOT VALID;
ALTER TABLE app.calibration_record VALIDATE CONSTRAINT fk_calibration_record_pm_cycle_id;

-- ---------------------------------------------------------------- 1c. indexes
-- one record completes one cycle (a replayed completion stores nothing; 23505)
CREATE UNIQUE INDEX IF NOT EXISTS ux_calibration_record_pm_cycle ON app.calibration_record (org_id, pm_cycle_id) WHERE pm_cycle_id IS NOT NULL;
CREATE INDEX IF NOT EXISTS ix_calibration_record_procedure_document_revision_id ON app.calibration_record (org_id, procedure_document_revision_id) WHERE procedure_document_revision_id IS NOT NULL;
CREATE INDEX IF NOT EXISTS ix_calibration_record_standard_asset_id ON app.calibration_record (org_id, standard_asset_id) WHERE standard_asset_id IS NOT NULL;
CREATE INDEX IF NOT EXISTS ix_calibration_record_source_work_order_id ON app.calibration_record (org_id, source_work_order_id) WHERE source_work_order_id IS NOT NULL;
-- the latest approved record per instrument and kind (status, reminders)
CREATE INDEX IF NOT EXISTS ix_calibration_record_kind_approved ON app.calibration_record (org_id, asset_id, record_kind, approved_at DESC) WHERE state = 'approved';

-- ---------------------------------------------------------------- 2. the seal keeps pm_cycle_id settable once from null
CREATE OR REPLACE FUNCTION app.tg_calibration_record_sealed() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE keep_cols text[] := ARRAY['row_version','updated_at','updated_by','follow_up_work_order_id','pm_cycle_id'];
BEGIN
  IF OLD.state = 'approved' AND (
       (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols)
       OR (OLD.follow_up_work_order_id IS NOT NULL AND NEW.follow_up_work_order_id IS DISTINCT FROM OLD.follow_up_work_order_id)
       OR (OLD.pm_cycle_id IS NOT NULL AND NEW.pm_cycle_id IS DISTINCT FROM OLD.pm_cycle_id)) THEN
    RAISE EXCEPTION 'calibration record % is approved and sealed; record a correction instead', OLD.number
      USING ERRCODE = 'WW001', CONSTRAINT = 'calibration_sealed';
  END IF;
  RETURN NEW;
END $$;

-- ---------------------------------------------------------------- 3. immutable keys: the M065 list plus four
DROP TRIGGER IF EXISTS tg_immutable_keys ON app.calibration_record;
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.calibration_record FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'number', 'asset_id', 'corrects_record_id', 'created_at', 'created_by',
  'record_kind', 'profile_code', 'profile_version', 'source_work_order_id');
