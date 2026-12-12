-- M082 (Run 7 fix round 3, FR-R7-1: the expired report export sweep removes the stored bytes of the export file).
-- Additive only: M001-M081 are not edited (applied on the run databases). Nothing is deleted and no existing value is rewritten.
-- No table is created.
-- 1. app.file_object.content_cleared_at timestamptz NULL: when the stored bytes of the file were removed from the file store by
--    the expired report export sweep. NULL = the content is in the store. The row, its metadata (name, type, size, sha256,
--    storage_key) and its audit stay; only the bytes go. Set once (WW003, labelled ck_file_object_content_cleared_once): once
--    not null it never changes and never goes back to null (app.tg_file_content_cleared_once, BEFORE UPDATE; fires after
--    tg_bump_row_version and before tg_immutable_keys, name order, and is independent of both). The INSERT is not guarded: the
--    file service inserts with the column absent (NULL).
--    Grants: the table-level GRANT SELECT, INSERT, UPDATE, DELETE to ww_app (M003) covers the column; no column-level grants
--    are used on this table. The trigger function is SECURITY INVOKER with search_path pinned (pg_catalog, pg_temp; it reads no
--    table) and EXECUTE revoked from PUBLIC (the M059 trigger-function form; a trigger fires without EXECUTE on its function).
-- Locks: ADD COLUMN of a nullable timestamptz without a default is catalog-only (brief ACCESS EXCLUSIVE, no scan or rewrite);
-- CREATE FUNCTION takes no table lock; CREATE TRIGGER takes a brief SHARE ROW EXCLUSIVE lock on app.file_object.

-- ---------------------------------------------------------------- 1. file_object.content_cleared_at (FR-R7-1)
ALTER TABLE app.file_object ADD COLUMN content_cleared_at timestamptz;
COMMENT ON COLUMN app.file_object.content_cleared_at IS 'M082 (Run 7 fix round 3 FR-R7-1): when the stored bytes were removed by the expired report export sweep; NULL = the content is in the store. The row, its metadata and its audit stay. Set once, never set back (WW003, ck_file_object_content_cleared_once).';

-- set once: NULL -> a time is the only change allowed; a set value never changes and never goes back to NULL (WW003, labelled)
CREATE FUNCTION app.tg_file_content_cleared_once() RETURNS trigger LANGUAGE plpgsql
  SET search_path = pg_catalog, pg_temp AS $$
BEGIN
  IF OLD.content_cleared_at IS NOT NULL AND NEW.content_cleared_at IS DISTINCT FROM OLD.content_cleared_at THEN
    RAISE EXCEPTION 'file % content_cleared_at is set once; it never changes or goes back to null', OLD.id
      USING ERRCODE = 'WW003', CONSTRAINT = 'ck_file_object_content_cleared_once';
  END IF;
  RETURN NEW;
END $$;
REVOKE ALL ON FUNCTION app.tg_file_content_cleared_once() FROM PUBLIC;
CREATE TRIGGER tg_file_content_cleared_once BEFORE UPDATE ON app.file_object
  FOR EACH ROW EXECUTE FUNCTION app.tg_file_content_cleared_once();
