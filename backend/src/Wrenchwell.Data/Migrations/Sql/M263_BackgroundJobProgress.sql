-- M263 (Run 13b round R4, the progress of an export or packet build; HCF-40, fork F1516). Additive only: M001-M130 and M200-M262 are not
-- edited. No new table, no data change: every existing job gets a null progress, which the CHECK holds.
-- app.background_job_record (M007) gains progress jsonb NULL: the job's progress while it builds (an object written by the job, read by
-- the export and packet status reads); null when the job reports none.
-- ck_background_job_record_progress: progress is a JSON object when set.
-- The table stays as M007 left it: ENABLE and FORCE ROW LEVEL SECURITY with ww_tenant_isolation, select, insert and update to ww_app,
-- tg_bump_row_version and tg_immutable_keys with no column arguments (id and org_id only), so the job can still update progress
-- while it builds; the new column is not added to tg_immutable_keys. No function and no trigger is added.
-- Re-runnable: ADD COLUMN IF NOT EXISTS, and the CHECK is dropped IF EXISTS before it is added.
-- Locks: ADD COLUMN nullable is catalog only (no rewrite); the CHECK is added NOT VALID (a short ACCESS EXCLUSIVE lock, no scan) and
-- validated after (a scan without rewrite under SHARE UPDATE EXCLUSIVE).

ALTER TABLE app.background_job_record ADD COLUMN IF NOT EXISTS progress jsonb;
ALTER TABLE app.background_job_record DROP CONSTRAINT IF EXISTS ck_background_job_record_progress;
ALTER TABLE app.background_job_record ADD CONSTRAINT ck_background_job_record_progress CHECK (progress IS NULL OR jsonb_typeof(progress) = 'object') NOT VALID;
ALTER TABLE app.background_job_record VALIDATE CONSTRAINT ck_background_job_record_progress;
