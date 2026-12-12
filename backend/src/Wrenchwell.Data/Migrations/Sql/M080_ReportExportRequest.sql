-- M080 (Run 7 round R3, ONB-R7-8 queued report exports above queue_rows; Functional Spec Onboarding v1 sections 3.5 and 4.4;
-- rulings DB-1 (renumbered at Gate 3: the spec's M076 is this M080), DB-2, RB-16, D13, D26, RS12; PLT-31-AC6, RPT-23).
-- Additive only: M001-M079 are not edited. Nothing is deleted and no existing value is rewritten.
-- 1. app.report_export_request (spec 3.5; retained, never deleted): one queued export of a catalog report (report_kind
--    catalog, report_code) or a saved report (report_kind saved, saved_report_id), exactly the column of its kind
--    (ck_report_export_request_source). Follows D22 exactly as M069-M072: composite primary key (org_id, id), UUIDv7 id,
--    every foreign key carries org_id, RLS ENABLE + FORCE with ww_tenant_isolation, REVOKE ALL FROM PUBLIC, ww_app SELECT,
--    INSERT and UPDATE only (no DELETE grant; tg_reject_delete stops every role, WW002), tg_reject_truncate,
--    tg_immutable_keys (WW003), tg_bump_row_version, an index on every foreign key.
--    requested_by: the requester (view, download and cancel are the requester's only; the service answers 404 to anyone
--    else). background_job_id: the app.background_job_record (job_kind report_export) queued in the same transaction, one
--    request per job (ux_report_export_request_job). filter: the compiled filter summary values as a JSON object (never rows,
--    at most 16 384 bytes, ck_report_export_request_filter_size). row_count: the count at request time, restated by the job
--    when it writes the file (the reporting.export.created event equals the file). status (state table 4.4):
--    queued | running | ready | failed | cancelled | expired. failure_code exactly for failed (ck_report_export_request_failure;
--    for example access_changed, export_too_large, source_error). file_id (app.file_object) exactly once ready: required for
--    ready, absent for queued, running, failed and cancelled (ck_report_export_request_file); an expired request keeps its
--    reference (the content is purged through the retention engine, the row and the audit stay). expires_at = ready +
--    export_retention_days (rule reporting.export, 30), required for ready and expired (ck_report_export_request_expires).
--    Transitions (tg_report_export_request_guard, WW001 ck_report_export_request_transition): queued > running | cancelled |
--    failed; running > ready | failed; ready > expired; failed, cancelled and expired are final (any change of a final row
--    beyond updated_at, updated_by and row_version is refused, WW001 ck_report_export_request_final). The requester,
--    kind, report, filter, job, created_at and created_by are immutable (WW003).
--    Indexes: "my exports" (org_id, requested_by, created_at DESC) (also the requested_by key's index); the saved report, the
--    file and the job keys; the expiry sweep over ready rows (org_id, expires_at) WHERE status = 'ready'.
--    The retention record type report_export (system-seed.json record_types, purge false: the row stays) and its platform
--    default (export_retention_days) are seed data, not SQL.
-- Locks: one new, empty table; the foreign keys take SHARE ROW EXCLUSIVE on app.app_user, app.saved_report, app.file_object
-- and app.background_job_record briefly (catalog only, nothing is scanned: the new table is empty).

-- ---------------------------------------------------------------- 1. report_export_request (ONB-R7-8)
CREATE TABLE app.report_export_request (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  requested_by uuid NOT NULL,
  report_kind text CHECK (report_kind IN ('catalog','saved')) NOT NULL,
  report_code text CHECK (report_code IS NULL OR report_code ~ '^[A-Za-z][A-Za-z0-9_.-]{1,59}$'),
  saved_report_id uuid,
  filter jsonb DEFAULT '{}'::jsonb CHECK (jsonb_typeof(filter) = 'object') NOT NULL,
  status text DEFAULT 'queued' CHECK (status IN ('queued','running','ready','failed','cancelled','expired')) NOT NULL,
  row_count integer CHECK (row_count IS NULL OR row_count >= 0),
  background_job_id uuid NOT NULL,
  failure_code text CHECK (failure_code IS NULL OR failure_code ~ '^[a-z][a-z0-9_]{1,59}$'),
  file_id uuid,
  expires_at timestamptz,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.report_export_request ADD CONSTRAINT pk_report_export_request PRIMARY KEY (org_id, id);
-- exactly the report reference of its kind
ALTER TABLE app.report_export_request ADD CONSTRAINT ck_report_export_request_source CHECK (
  (report_kind = 'catalog' AND report_code IS NOT NULL AND saved_report_id IS NULL)
  OR (report_kind = 'saved' AND saved_report_id IS NOT NULL AND report_code IS NULL));
-- the filter summary, never rows: at most 16 KB
ALTER TABLE app.report_export_request ADD CONSTRAINT ck_report_export_request_filter_size CHECK (octet_length(filter::text) <= 16384);
-- a failure code exactly for a failed request
ALTER TABLE app.report_export_request ADD CONSTRAINT ck_report_export_request_failure CHECK ((status = 'failed') = (failure_code IS NOT NULL));
-- a file exactly once ready (an expired request keeps its reference; its content is purged by the retention engine)
ALTER TABLE app.report_export_request ADD CONSTRAINT ck_report_export_request_file CHECK (
  (status <> 'ready' OR file_id IS NOT NULL)
  AND (status NOT IN ('queued','running','failed','cancelled') OR file_id IS NULL));
-- a ready or expired request names when its file expires
ALTER TABLE app.report_export_request ADD CONSTRAINT ck_report_export_request_expires CHECK (status NOT IN ('ready','expired') OR expires_at IS NOT NULL);
ALTER TABLE app.report_export_request ADD CONSTRAINT fk_report_export_request_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.report_export_request ADD CONSTRAINT fk_report_export_request_requested_by FOREIGN KEY (org_id, requested_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.report_export_request ADD CONSTRAINT fk_report_export_request_saved_report_id FOREIGN KEY (org_id, saved_report_id) REFERENCES app.saved_report (org_id, id);
ALTER TABLE app.report_export_request ADD CONSTRAINT fk_report_export_request_background_job_id FOREIGN KEY (org_id, background_job_id) REFERENCES app.background_job_record (org_id, id);
ALTER TABLE app.report_export_request ADD CONSTRAINT fk_report_export_request_file_id FOREIGN KEY (org_id, file_id) REFERENCES app.file_object (org_id, id);
-- "my exports", newest first (also the requested_by key's index)
CREATE INDEX ix_report_export_request_requester ON app.report_export_request (org_id, requested_by, created_at DESC);
-- one request per job (also the background_job_id key's index)
CREATE UNIQUE INDEX ux_report_export_request_job ON app.report_export_request (org_id, background_job_id);
CREATE INDEX ix_report_export_request_saved_report_id ON app.report_export_request (org_id, saved_report_id) WHERE saved_report_id IS NOT NULL;
CREATE INDEX ix_report_export_request_file_id ON app.report_export_request (org_id, file_id) WHERE file_id IS NOT NULL;
-- the expiry sweep
CREATE INDEX ix_report_export_request_expiry ON app.report_export_request (org_id, expires_at) WHERE status = 'ready';
ALTER TABLE app.report_export_request ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.report_export_request FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.report_export_request AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.report_export_request FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.report_export_request TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.report_export_request FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.report_export_request FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.report_export_request FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.report_export_request FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'requested_by', 'report_kind', 'report_code', 'saved_report_id', 'filter', 'background_job_id', 'created_at', 'created_by');

-- the state table 4.4 moves only; a final request never changes again (WW001, labelled). Fires after tg_immutable_keys (name order).
CREATE FUNCTION app.tg_report_export_request_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.status IN ('failed','cancelled','expired') THEN
    IF (to_jsonb(NEW) - ARRAY['row_version','updated_at','updated_by'])
         IS DISTINCT FROM (to_jsonb(OLD) - ARRAY['row_version','updated_at','updated_by']) THEN
      RAISE EXCEPTION 'Report export request % is %; it never changes again', OLD.id, OLD.status
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_report_export_request_final';
    END IF;
  ELSIF NEW.status IS DISTINCT FROM OLD.status AND NOT (
       (OLD.status = 'queued' AND NEW.status IN ('running','cancelled','failed'))
    OR (OLD.status = 'running' AND NEW.status IN ('ready','failed'))
    OR (OLD.status = 'ready' AND NEW.status = 'expired')) THEN
    RAISE EXCEPTION 'Report export request % cannot move from % to %', OLD.id, OLD.status, NEW.status
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_report_export_request_transition';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_report_export_request_guard BEFORE UPDATE ON app.report_export_request
  FOR EACH ROW EXECUTE FUNCTION app.tg_report_export_request_guard();
