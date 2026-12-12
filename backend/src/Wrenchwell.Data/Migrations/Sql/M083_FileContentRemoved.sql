-- M083 (Run 7 fix round 3, FR-R7-1 review item 4: the removal of the stored bytes of a cleared file is marked when it really happened).
-- Additive only: M001-M082 are not edited (applied on the run databases). Nothing is deleted and no existing value is rewritten.
-- No table is created.
-- 1. app.file_object.content_removed_at timestamptz NULL: when the stored bytes of a file whose content_cleared_at is set were
--    really removed from the file store (IFileService.RemoveClearedContentAsync, phase 2 of the sweep). NULL = not yet removed,
--    or the content was never cleared. It may be set only when content_cleared_at is not null
--    (ck_file_object_content_removed_after_cleared; content_cleared_at is itself set once, M082, so the pair stays true).
--    Set once (WW003, labelled ck_file_object_content_removed_once): once not null it never changes and never goes back to null
--    (app.tg_file_content_removed_once, BEFORE UPDATE; fires after tg_bump_row_version and tg_file_content_cleared_once and
--    before tg_immutable_keys, name order, and is independent of all three). The INSERT is not guarded: the file service inserts
--    with the column absent (NULL), and the CHECK refuses an INSERT that sets it without content_cleared_at.
--    Index ix_file_object_content_to_remove (content_cleared_at) WHERE content_cleared_at IS NOT NULL AND content_removed_at IS
--    NULL: the rows whose bytes are still to remove, oldest stamp first; it holds only the pending rows, so it stays small.
--    Grants: the table-level GRANT SELECT, INSERT, UPDATE, DELETE to ww_app (M003) covers the column; no column-level grants
--    are used on this table. The trigger function is SECURITY INVOKER with search_path pinned (pg_catalog, pg_temp; it reads no
--    table) and EXECUTE revoked from PUBLIC (the M059 trigger-function form; a trigger fires without EXECUTE on its function).
-- Locks: ADD COLUMN of a nullable timestamptz without a default is catalog-only (brief ACCESS EXCLUSIVE, no scan or rewrite);
-- ADD CONSTRAINT CHECK (not NOT VALID) is verified by one scan of app.file_object under ACCESS EXCLUSIVE (no rewrite; every
-- existing row has the new column NULL, so it passes); CREATE INDEX (not CONCURRENTLY, inside the runner's transaction like every earlier index) takes a SHARE lock on
-- app.file_object for one scan (writes wait, reads go on); CREATE FUNCTION takes no table lock; CREATE TRIGGER takes a brief
-- SHARE ROW EXCLUSIVE lock on app.file_object.

-- ---------------------------------------------------------------- 1. file_object.content_removed_at (FR-R7-1 review item 4)
ALTER TABLE app.file_object ADD COLUMN content_removed_at timestamptz;
ALTER TABLE app.file_object ADD CONSTRAINT ck_file_object_content_removed_after_cleared CHECK (content_removed_at IS NULL OR content_cleared_at IS NOT NULL);
COMMENT ON COLUMN app.file_object.content_removed_at IS 'M083 (Run 7 fix round 3 FR-R7-1 review item 4): when the stored bytes of a cleared file (content_cleared_at set) were really removed from the file store; NULL = not yet removed or not cleared. Only with content_cleared_at (ck_file_object_content_removed_after_cleared). Set once, never set back (WW003, ck_file_object_content_removed_once).';

-- the rows whose bytes are still to remove, oldest stamp first (IFileService.RemoveClearedContentAsync)
CREATE INDEX ix_file_object_content_to_remove ON app.file_object (content_cleared_at)
  WHERE content_cleared_at IS NOT NULL AND content_removed_at IS NULL;

-- set once: NULL -> a time is the only change allowed; a set value never changes and never goes back to NULL (WW003, labelled)
CREATE FUNCTION app.tg_file_content_removed_once() RETURNS trigger LANGUAGE plpgsql
  SET search_path = pg_catalog, pg_temp AS $$
BEGIN
  IF OLD.content_removed_at IS NOT NULL AND NEW.content_removed_at IS DISTINCT FROM OLD.content_removed_at THEN
    RAISE EXCEPTION 'file % content_removed_at is set once; it never changes or goes back to null', OLD.id
      USING ERRCODE = 'WW003', CONSTRAINT = 'ck_file_object_content_removed_once';
  END IF;
  RETURN NEW;
END $$;
REVOKE ALL ON FUNCTION app.tg_file_content_removed_once() FROM PUBLIC;
CREATE TRIGGER tg_file_content_removed_once BEFORE UPDATE ON app.file_object
  FOR EACH ROW EXECUTE FUNCTION app.tg_file_content_removed_once();
