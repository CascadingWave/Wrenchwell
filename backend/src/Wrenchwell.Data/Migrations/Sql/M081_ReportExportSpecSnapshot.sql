-- M081 (Run 7 Gate 4 review fix loop, item 39; ONB-R7-8 queued report exports, Functional Spec Onboarding v1 section 3.5).
-- Additive only: M001-M080 are not edited (M080 is applied on the run databases). Nothing is deleted and no existing value is
-- rewritten. No table is created.
-- 1. app.report_export_request.spec_snapshot jsonb NULL: the saved report spec as it stood when the export was queued (the
--    job compiles this snapshot, never the live saved report, so a later edit of the report does not change a queued export).
--    NULL for a catalog report (report_kind catalog). Before M081 the snapshot rode in filter.spec, but filter is capped at
--    16 384 bytes (ck_report_export_request_filter_size) while a saved spec may be up to 20 480 bytes
--    (SavedReportService.SpecMaxBytes), so a large saved report could not be queued. Shape and size
--    (ck_report_export_request_spec_size): a JSON object of at most 40 960 bytes as jsonb text (room for a 20 480-byte compact
--    spec once jsonb re-renders it with spaces after separators). The service checks the spec size first; this CHECK is the
--    floor. filter keeps its own 16 384-byte cap for the filter summary values.
--    Immutable like filter (WW003): tg_immutable_keys is re-created under the same name and timing with spec_snapshot added to
--    its column list (the M034 / M037 / M042 / M047 pattern), so the M080 note "tg_report_export_request_guard fires after
--    tg_immutable_keys (name order)" stays true. The final-row guard (to_jsonb(NEW) minus the bookkeeping columns) already
--    covers the new column. Grants: the table-level GRANT SELECT, INSERT, UPDATE to ww_app (M080) covers the column; no
--    column-level grants are used on this table.
-- Locks: ADD COLUMN of a nullable jsonb without a default is catalog-only (no rewrite); the CHECK is added NOT VALID and then
-- validated (a SHARE UPDATE EXCLUSIVE scan of app.report_export_request; every existing row is NULL); the trigger swap takes a
-- brief SHARE ROW EXCLUSIVE lock on app.report_export_request.

-- ---------------------------------------------------------------- 1. report_export_request.spec_snapshot (ONB-R7-8)
ALTER TABLE app.report_export_request ADD COLUMN spec_snapshot jsonb;
-- the saved report spec as queued: a JSON object of at most 40 KB as jsonb text
ALTER TABLE app.report_export_request ADD CONSTRAINT ck_report_export_request_spec_size CHECK (
  spec_snapshot IS NULL OR (jsonb_typeof(spec_snapshot) = 'object' AND octet_length(spec_snapshot::text) <= 40960)) NOT VALID;
ALTER TABLE app.report_export_request VALIDATE CONSTRAINT ck_report_export_request_spec_size;
COMMENT ON COLUMN app.report_export_request.spec_snapshot IS 'M081: the saved report spec (JSON object) as it stood when the export was queued, NULL for a catalog report. At most 40960 bytes as jsonb text (ck_report_export_request_spec_size). Immutable (tg_immutable_keys, WW003).';

-- written once, in the queue INSERT; never changed afterwards (WW003). Same trigger name and timing as M080.
DROP TRIGGER tg_immutable_keys ON app.report_export_request;
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.report_export_request FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'requested_by', 'report_kind', 'report_code', 'saved_report_id', 'filter', 'spec_snapshot', 'background_job_id', 'created_at', 'created_by');
