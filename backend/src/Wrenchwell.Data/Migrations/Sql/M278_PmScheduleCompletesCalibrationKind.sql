-- M278 (Run 15 round R6, the calibration PM link; Functional Spec Pack D R6 sections 3.6, 4.6, 4.7 and 10 (proposed M308; section 1 says
-- M308, section 1 glue item 7 says M307, SA27); FDA-24, FDA-25; Addendum PD26 (the calibration schedule is a PM that completes from the
-- approved calibration record), PD31; rc_R6 R6-RC3 (a closed two-value kind, not a free completes_record_type, so two PMs on one
-- instrument never complete each other); fork F1600 (the next free number)). Additive only: M001-M130 and M200-M277 are not edited. No
-- new table, no data change: every existing PM keeps completes_calibration_kind null (it completes as today).
-- 1. app.pm_schedule.completes_calibration_kind text NULL: calibration | accuracy_check (ck_pm_schedule_completes_calibration_kind). Set by
--    a person on the PM form (a tenant field; a pack PM definition never sets it); the PM kind (maintenance or inspection_periodic), the
--    instrument targets and the change control of a regulated PM are the service's rules (422 completes_record_requires_instrument).
--    Updatable (tg_immutable_keys of pm_schedule, number, created_at and created_by, is unchanged).
-- 2. ix_pm_schedule_completes_calibration_kind (org_id, completes_calibration_kind) WHERE completes_calibration_kind IS NOT NULL: the
--    completion port's lookup of the active PMs of a kind and the no-schedule row source (spec section 10 "an index for the no-schedule
--    source").
-- Unchanged: tg_a_pm_schedule_state, tg_pm_schedule_protected_editors, tg_bump_row_version, tg_reject_delete, tg_reject_truncate, RLS
-- (ENABLE and FORCE, ww_tenant_isolation) and the grants (SELECT, INSERT, UPDATE; no DELETE). No SECURITY DEFINER function.
-- Re-runnable: ADD COLUMN IF NOT EXISTS; the CHECK is dropped IF EXISTS before it is added; CREATE INDEX IF NOT EXISTS.
-- Locks: ADD COLUMN nullable without default is catalog only; the CHECK is added NOT VALID (short ACCESS EXCLUSIVE, no scan) and validated
-- after (a scan without rewrite under SHARE UPDATE EXCLUSIVE); CREATE INDEX takes SHARE on app.pm_schedule for the build (a configuration
-- table, hundreds of rows per organization).

ALTER TABLE app.pm_schedule ADD COLUMN IF NOT EXISTS completes_calibration_kind text;
ALTER TABLE app.pm_schedule DROP CONSTRAINT IF EXISTS ck_pm_schedule_completes_calibration_kind;
ALTER TABLE app.pm_schedule ADD CONSTRAINT ck_pm_schedule_completes_calibration_kind CHECK (
  completes_calibration_kind IS NULL OR completes_calibration_kind IN ('calibration','accuracy_check')) NOT VALID;
ALTER TABLE app.pm_schedule VALIDATE CONSTRAINT ck_pm_schedule_completes_calibration_kind;
CREATE INDEX IF NOT EXISTS ix_pm_schedule_completes_calibration_kind ON app.pm_schedule (org_id, completes_calibration_kind) WHERE completes_calibration_kind IS NOT NULL;
