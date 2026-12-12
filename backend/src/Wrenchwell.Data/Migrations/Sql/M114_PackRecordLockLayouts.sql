-- M114 (Run 12 round R1, Pack A Safety foundation; Functional Spec Safety R1 sections 2.3, 2.5, 3.2; Addendum S1, S2, S5f; forks F501, F523,
-- F550). Additive only: M001-M113 and M200-M210 are not edited.
-- 1. app.pack_record gains layout_version (the layout the record was made under, stamped at create), locked_at and locked_by_signature_id
--    (lock on signing, S5f / F501: set in the same UPDATE as the closing status locked). Once locked_at is set the record's fields, title
--    and asset_id never change (WW001 ck_pack_record_locked; the service answers 409 record_locked) and the lock columns never change; all
--    three columns are write-once (from null). locked_at is the database clock of the locking (within 120 seconds of clock_timestamp(), the
--    M111 technical tolerance; else 23514). The lock follows the final signature: locked_by_signature_id is a signature of this record.
-- 2. rules.record_type gains layouts (a jsonb array of versioned layouts, S1) and current_layout_version. The array is append-only: an
--    UPDATE may add elements at the end, never edit, reorder or remove one (WW001 ck_record_type_layouts_append_only); a layout_version
--    appears once; current_layout_version names a layout of the array. The loader (ww_owner) is the only writer (ww_app has SELECT only).
-- 3. platform.pack_content_version gains content_sha256 (lower hex SHA-256 of the pack file bytes, F523), write-once; the loader refuses a
--    same version with another hash (pack_content_changed_in_place). Existing rows keep null (no hash was taken when they were loaded).
-- Locks: ALTER TABLE ADD COLUMN on app.pack_record, rules.record_type and platform.pack_content_version (nullable, no default: catalog-only,
-- no rewrite); one CHECK and one FK on app.pack_record validated over the existing rows (all null, a short scan); new triggers.

-- ---------------------------------------------------------------- 1. pack_record lock on signing
ALTER TABLE app.pack_record ADD COLUMN layout_version integer CONSTRAINT ck_pack_record_layout_version CHECK (layout_version IS NULL OR layout_version >= 1);
ALTER TABLE app.pack_record ADD COLUMN locked_at timestamptz;
ALTER TABLE app.pack_record ADD COLUMN locked_by_signature_id uuid;
ALTER TABLE app.pack_record ADD CONSTRAINT ck_pack_record_lock CHECK ((locked_at IS NULL) = (locked_by_signature_id IS NULL));
ALTER TABLE app.pack_record ADD CONSTRAINT fk_pack_record_locked_by_signature_id FOREIGN KEY (org_id, locked_by_signature_id) REFERENCES app.record_signature (org_id, id);
CREATE INDEX ix_pack_record_locked_by_signature_id ON app.pack_record (org_id, locked_by_signature_id) WHERE locked_by_signature_id IS NOT NULL;
CREATE FUNCTION app.tg_pack_record_lock() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF TG_OP = 'INSERT' THEN
    IF NEW.locked_at IS NOT NULL THEN
      RAISE EXCEPTION 'pack record %: a record is locked by its final signature, never at create', NEW.id USING ERRCODE = 'WW001', CONSTRAINT = 'ck_pack_record_locked';
    END IF;
    RETURN NEW;
  END IF;
  IF OLD.locked_at IS NOT NULL THEN
    IF NEW.fields IS DISTINCT FROM OLD.fields OR NEW.title IS DISTINCT FROM OLD.title OR NEW.asset_id IS DISTINCT FROM OLD.asset_id
       OR NEW.locked_at IS DISTINCT FROM OLD.locked_at OR NEW.locked_by_signature_id IS DISTINCT FROM OLD.locked_by_signature_id THEN
      RAISE EXCEPTION 'pack record % is locked by its signature; a correction is an addendum', OLD.id USING ERRCODE = 'WW001', CONSTRAINT = 'ck_pack_record_locked';
    END IF;
    RETURN NEW;
  END IF;
  IF NEW.locked_at IS NOT NULL THEN
    IF NEW.org_id IS NOT DISTINCT FROM NULLIF(current_setting('app.org_id', true), '')::uuid
       AND abs(extract(epoch FROM (NEW.locked_at - clock_timestamp()))) > 120 THEN
      RAISE EXCEPTION 'pack record %: locked_at must be the database clock of the locking', NEW.id USING ERRCODE = 'check_violation';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM app.record_signature s WHERE s.org_id = NEW.org_id AND s.id = NEW.locked_by_signature_id AND s.pack_record_id = NEW.id) THEN
      RAISE EXCEPTION 'pack record %: the lock names a signature of another record', NEW.id USING ERRCODE = 'WW001', CONSTRAINT = 'ck_pack_record_locked';
    END IF;
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_b_pack_record_lock BEFORE INSERT OR UPDATE ON app.pack_record FOR EACH ROW EXECUTE FUNCTION app.tg_pack_record_lock();
CREATE TRIGGER tg_c_pack_record_write_once BEFORE UPDATE ON app.pack_record FOR EACH ROW EXECUTE FUNCTION app.tg_r3_write_once('layout_version', 'locked_at', 'locked_by_signature_id');

-- ---------------------------------------------------------------- 2. record_type versioned layouts (append-only)
ALTER TABLE rules.record_type ADD COLUMN layouts jsonb CONSTRAINT ck_record_type_layouts CHECK (layouts IS NULL OR jsonb_typeof(layouts) = 'array');
ALTER TABLE rules.record_type ADD COLUMN current_layout_version integer CONSTRAINT ck_record_type_current_layout_version CHECK (current_layout_version IS NULL OR current_layout_version >= 1);
CREATE FUNCTION rules.tg_record_type_layouts() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  n integer := 0;
  o integer := 0;
  i integer;
BEGIN
  IF NEW.layouts IS NOT NULL AND jsonb_typeof(NEW.layouts) <> 'array' THEN
    RETURN NEW; -- ck_record_type_layouts refuses it
  END IF;
  n := coalesce(jsonb_array_length(NEW.layouts), 0);
  IF TG_OP = 'UPDATE' AND OLD.layouts IS NOT NULL THEN
    o := jsonb_array_length(OLD.layouts);
    IF NEW.layouts IS NULL OR n < o THEN
      RAISE EXCEPTION 'record type %: a layout is never removed (append-only)', OLD.code USING ERRCODE = 'WW001', CONSTRAINT = 'ck_record_type_layouts_append_only';
    END IF;
    FOR i IN 0 .. o - 1 LOOP
      IF NEW.layouts -> i IS DISTINCT FROM OLD.layouts -> i THEN
        RAISE EXCEPTION 'record type %: layout % is never edited (append-only)', OLD.code, i USING ERRCODE = 'WW001', CONSTRAINT = 'ck_record_type_layouts_append_only';
      END IF;
    END LOOP;
  END IF;
  FOR i IN o .. n - 1 LOOP
    IF jsonb_typeof(NEW.layouts -> i) <> 'object' OR coalesce(jsonb_typeof(NEW.layouts -> i -> 'layout_version'), '') <> 'number'
       OR NOT jsonb_path_exists(NEW.layouts -> i, '$.layout_version ? (@ >= 1 && @ == @.floor())') THEN
      RAISE EXCEPTION 'record type %: layout % has no layout_version', NEW.code, i USING ERRCODE = 'WW001', CONSTRAINT = 'ck_record_type_layouts_append_only';
    END IF;
    IF (SELECT count(*) FROM jsonb_array_elements(NEW.layouts) e WHERE e -> 'layout_version' = NEW.layouts -> i -> 'layout_version') > 1 THEN
      RAISE EXCEPTION 'record type %: layout_version % appears twice', NEW.code, NEW.layouts -> i ->> 'layout_version' USING ERRCODE = 'WW001', CONSTRAINT = 'ck_record_type_layouts_append_only';
    END IF;
  END LOOP;
  IF NEW.current_layout_version IS NOT NULL
     AND NOT coalesce(jsonb_path_exists(NEW.layouts, '$[*] ? (@.layout_version == $v)', jsonb_build_object('v', NEW.current_layout_version)), false) THEN
    RAISE EXCEPTION 'record type %: current layout % is not a layout of the type', NEW.code, NEW.current_layout_version USING ERRCODE = 'WW001', CONSTRAINT = 'ck_record_type_layouts_append_only';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_record_type_layouts BEFORE INSERT OR UPDATE ON rules.record_type FOR EACH ROW EXECUTE FUNCTION rules.tg_record_type_layouts();

-- ---------------------------------------------------------------- 3. pack content hash
ALTER TABLE platform.pack_content_version ADD COLUMN content_sha256 text CONSTRAINT ck_pack_content_version_content_sha256 CHECK (content_sha256 IS NULL OR content_sha256 ~ '^[0-9a-f]{64}$');
CREATE TRIGGER tg_a_pack_content_version_hash_once BEFORE UPDATE ON platform.pack_content_version FOR EACH ROW EXECUTE FUNCTION app.tg_r3_write_once('content_sha256');
