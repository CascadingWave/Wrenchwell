-- M089 (Run 9 round R2, part A: PEN-13 generic pack records; Functional Spec Pack enablement R2 sections 2.1, 3.1, 8; Addendum D1, D6, D9,
-- D30; forks K511, K512, K520, K525). Additive only: M001-M088 are not edited.
-- 1. rules.record_type gains the pack columns: fields_schema (the record form), status_list (array of {code, label, closing}; a regulated
--    type with a status list names at least one closing status), signature_level (the pack default, simple or part11) and pack_code (null
--    for core types). The catalog stays platform data without org_id (K511): pack types are registered by SystemSeeder as ww_owner; the
--    per-organization effect is the pack switch.
-- 2. platform.pack_content_version.content: the registered manifest of a pack content version (transaction types and attribute
--    definitions are materialized from it into tenant rows when an organization switches the pack on).
-- 3. app.pack_record: one record of a registered pack type at a site. Status validated against the type's status_list by trigger; a
--    closed record never changes its fields; a closed regulated record never changes at all (WW001). No DELETE grant; the delete guard
--    resolves the type by the row (not the table name) and refuses inside retention or unstamped (purge of pack types is Deferred).
-- 4. app.pack_record_addendum: a dated correction of a record (field change, note, calculation recompute); insert-only.
-- 5. app.record_signature: a signature of a pack record version; fully immutable; actor_kind human only (D9); the part11 method CHECK;
--    the K520 insert backstop: the signer is the creating person, never the system actor, an active user.
-- Locks: three new, empty tables; ALTER TABLE ADD COLUMN on rules.record_type and platform.pack_content_version (catalog-only, no rewrite).

-- ---------------------------------------------------------------- 1. record type pack columns
ALTER TABLE rules.record_type ADD COLUMN fields_schema jsonb
  CONSTRAINT ck_record_type_fields_schema CHECK (fields_schema IS NULL OR jsonb_typeof(fields_schema) = 'array');
ALTER TABLE rules.record_type ADD COLUMN status_list jsonb
  CONSTRAINT ck_record_type_status_list CHECK (status_list IS NULL OR (jsonb_typeof(status_list) = 'array' AND jsonb_array_length(status_list) >= 1));
ALTER TABLE rules.record_type ADD COLUMN signature_level text
  CONSTRAINT ck_record_type_signature_level CHECK (signature_level IS NULL OR signature_level IN ('simple','part11'));
ALTER TABLE rules.record_type ADD COLUMN pack_code text
  CONSTRAINT ck_record_type_pack_code CHECK (pack_code IS NULL OR pack_code ~ '^[a-z][a-z0-9_]{1,59}$');
-- a regulated type with statuses names at least one closing status
ALTER TABLE rules.record_type ADD CONSTRAINT ck_record_type_regulated_closing CHECK (
  status_list IS NULL OR NOT regulated OR jsonb_path_exists(status_list, '$[*] ? (@.closing == true)'));
CREATE INDEX ix_record_type_pack_code ON rules.record_type (pack_code) WHERE pack_code IS NOT NULL;

-- ---------------------------------------------------------------- 2. pack content manifest
ALTER TABLE platform.pack_content_version ADD COLUMN content jsonb
  CONSTRAINT ck_pack_content_version_content CHECK (content IS NULL OR jsonb_typeof(content) = 'object');

-- ---------------------------------------------------------------- 3. pack_record
CREATE TABLE app.pack_record (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  record_type_id uuid NOT NULL,
  site_id uuid NOT NULL,
  asset_id uuid,
  location_node_id uuid,
  title text CHECK (char_length(btrim(title)) BETWEEN 1 AND 200) NOT NULL,
  status text CHECK (status ~ '^[a-z][a-z0-9_]{0,59}$') NOT NULL,
  fields jsonb DEFAULT '{}' CHECK (jsonb_typeof(fields) = 'object') NOT NULL,
  record_version integer DEFAULT 1 CHECK (record_version >= 1) NOT NULL,
  closed_at timestamptz,
  closed_by uuid,
  sealed_regulated boolean DEFAULT false NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.pack_record ADD CONSTRAINT pk_pack_record PRIMARY KEY (org_id, id);
ALTER TABLE app.pack_record ADD CONSTRAINT ck_pack_record_closed CHECK ((closed_at IS NULL) = (closed_by IS NULL) AND (closed_at IS NOT NULL OR NOT sealed_regulated));
ALTER TABLE app.pack_record ADD CONSTRAINT fk_pack_record_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.pack_record ADD CONSTRAINT fk_pack_record_record_type_id FOREIGN KEY (record_type_id) REFERENCES rules.record_type (id);
ALTER TABLE app.pack_record ADD CONSTRAINT fk_pack_record_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.pack_record ADD CONSTRAINT fk_pack_record_asset_id FOREIGN KEY (org_id, asset_id) REFERENCES app.asset (org_id, id);
ALTER TABLE app.pack_record ADD CONSTRAINT fk_pack_record_location_node_id FOREIGN KEY (org_id, location_node_id) REFERENCES app.location_node (org_id, id);
ALTER TABLE app.pack_record ADD CONSTRAINT fk_pack_record_closed_by FOREIGN KEY (org_id, closed_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_pack_record_record_type_id ON app.pack_record (record_type_id);
CREATE INDEX ix_pack_record_site ON app.pack_record (org_id, site_id, record_type_id, status);
CREATE INDEX ix_pack_record_asset_id ON app.pack_record (org_id, asset_id) WHERE asset_id IS NOT NULL;
CREATE INDEX ix_pack_record_location_node_id ON app.pack_record (org_id, location_node_id) WHERE location_node_id IS NOT NULL;
CREATE INDEX ix_pack_record_closed_by ON app.pack_record (org_id, closed_by) WHERE closed_by IS NOT NULL;
ALTER TABLE app.pack_record ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.pack_record FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.pack_record AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.pack_record FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.pack_record TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.pack_record FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.pack_record FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.pack_record FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.pack_record FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('record_type_id', 'site_id', 'created_at', 'created_by');
-- the status exists in the type's status list; a closed record never changes its fields; a closed regulated record never changes (WW001)
CREATE FUNCTION app.tg_pack_record_guard() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE statuses jsonb;
BEGIN
  SELECT t.status_list INTO statuses FROM rules.record_type t WHERE t.id = NEW.record_type_id;
  IF statuses IS NULL OR NOT jsonb_path_exists(statuses, '$[*] ? (@.code == $s)', jsonb_build_object('s', NEW.status)) THEN
    RAISE EXCEPTION 'pack record %: status % is not a status of its record type', NEW.id, NEW.status USING ERRCODE = 'WW001', CONSTRAINT = 'ck_pack_record_status';
  END IF;
  IF TG_OP = 'UPDATE' AND OLD.closed_at IS NOT NULL THEN
    IF OLD.sealed_regulated AND (to_jsonb(NEW) - ARRAY['row_version','updated_at','updated_by']) IS DISTINCT FROM (to_jsonb(OLD) - ARRAY['row_version','updated_at','updated_by']) THEN
      RAISE EXCEPTION 'pack record % is closed and regulated and cannot change', OLD.id USING ERRCODE = 'WW001', CONSTRAINT = 'ck_pack_record_sealed';
    END IF;
    IF NEW.fields IS DISTINCT FROM OLD.fields THEN
      RAISE EXCEPTION 'pack record % is closed; its fields change only by addendum', OLD.id USING ERRCODE = 'WW001', CONSTRAINT = 'ck_pack_record_sealed';
    END IF;
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_pack_record_guard BEFORE INSERT OR UPDATE ON app.pack_record FOR EACH ROW EXECUTE FUNCTION app.tg_pack_record_guard();
-- the delete guard of a shared table: the record type comes from the row; a record inside its retention period or not stamped is refused
-- first; pack types are not purgeable (purge of pack records is Deferred: the shared rules.tg_guard_retention_delete resolves by table name)
CREATE FUNCTION app.tg_guard_pack_record_delete() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE rt rules.record_type%ROWTYPE;
  known boolean;
BEGIN
  SELECT * INTO rt FROM rules.record_type WHERE id = OLD.record_type_id;
  known := FOUND;
  IF NOT EXISTS (SELECT 1 FROM rules.retention_stamp s WHERE s.org_id = OLD.org_id AND s.record_type_id = OLD.record_type_id AND s.record_id = OLD.id
      AND s.status = 'eligible_kept' AND s.retain_until < current_date) THEN
    RAISE EXCEPTION 'delete refused: record is inside its retention period or not stamped' USING ERRCODE = 'WW002';
  END IF;
  IF NOT known OR NOT rt.purge_supported THEN
    RAISE EXCEPTION 'record type % is not purgeable', coalesce(rt.code, OLD.record_type_id::text) USING ERRCODE = 'WW002';
  END IF;
  RAISE EXCEPTION 'delete refused: purge of pack records is not available' USING ERRCODE = 'WW002';
END $$;
CREATE TRIGGER tg_guard_retention_delete BEFORE DELETE ON app.pack_record FOR EACH ROW EXECUTE FUNCTION app.tg_guard_pack_record_delete();

-- ---------------------------------------------------------------- 4. pack_record_addendum
CREATE TABLE app.pack_record_addendum (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  pack_record_id uuid NOT NULL,
  seq integer CHECK (seq >= 1) NOT NULL,
  kind text CHECK (kind IN ('field_change','note','calc_recompute')) NOT NULL,
  field_code text CHECK (field_code IS NULL OR field_code ~ '^[a-z][a-z0-9_]{0,59}$'),
  old_value jsonb,
  new_value jsonb,
  reason text CHECK (char_length(btrim(reason)) BETWEEN 3 AND 1000) NOT NULL,
  calc_run_id uuid,
  signature_id uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.pack_record_addendum ADD CONSTRAINT pk_pack_record_addendum PRIMARY KEY (org_id, id);
ALTER TABLE app.pack_record_addendum ADD CONSTRAINT uq_pack_record_addendum_seq UNIQUE (org_id, pack_record_id, seq);
ALTER TABLE app.pack_record_addendum ADD CONSTRAINT ck_pack_record_addendum_kind CHECK (
  (kind <> 'field_change' OR field_code IS NOT NULL) AND (kind <> 'calc_recompute' OR calc_run_id IS NOT NULL));
ALTER TABLE app.pack_record_addendum ADD CONSTRAINT fk_pack_record_addendum_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.pack_record_addendum ADD CONSTRAINT fk_pack_record_addendum_pack_record_id FOREIGN KEY (org_id, pack_record_id) REFERENCES app.pack_record (org_id, id);
ALTER TABLE app.pack_record_addendum ADD CONSTRAINT fk_pack_record_addendum_calc_run_id FOREIGN KEY (org_id, calc_run_id) REFERENCES app.calc_run (org_id, id);
CREATE INDEX ix_pack_record_addendum_calc_run_id ON app.pack_record_addendum (org_id, calc_run_id) WHERE calc_run_id IS NOT NULL;
ALTER TABLE app.pack_record_addendum ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.pack_record_addendum FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.pack_record_addendum AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.pack_record_addendum FROM PUBLIC;
GRANT SELECT, INSERT ON app.pack_record_addendum TO ww_app;
CREATE TRIGGER tg_a_pack_record_addendum_frozen BEFORE UPDATE OR DELETE ON app.pack_record_addendum FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.pack_record_addendum FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();

-- ---------------------------------------------------------------- 5. record_signature
CREATE TABLE app.record_signature (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  pack_record_id uuid NOT NULL,
  record_version integer CHECK (record_version >= 1) NOT NULL,
  signer_user_id uuid NOT NULL,
  signer_name_printed text CHECK (char_length(btrim(signer_name_printed)) BETWEEN 1 AND 200) NOT NULL,
  meaning text CHECK (char_length(btrim(meaning)) BETWEEN 1 AND 200) NOT NULL,
  signed_at timestamptz NOT NULL,
  level text CHECK (level IN ('simple','part11')) NOT NULL,
  auth_method text CHECK (auth_method IN ('session','credential','pin','credential_and_second_factor')) NOT NULL,
  record_hash bytea CHECK (octet_length(record_hash) = 32) NOT NULL,
  hash_alg text NOT NULL DEFAULT 'sha256-jcs' CHECK (hash_alg IN ('sha256-jcs')),
  signed_content jsonb CHECK (signed_content IS NULL OR jsonb_typeof(signed_content) = 'object'),
  actor_kind text NOT NULL DEFAULT 'human' CHECK (actor_kind = 'human'),
  session_id uuid,
  slot_no integer CHECK (slot_no IS NULL OR slot_no >= 1),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.record_signature ADD CONSTRAINT pk_record_signature PRIMARY KEY (org_id, id);
-- D9: a Part 11 style signature is password and second factor at each signing
ALTER TABLE app.record_signature ADD CONSTRAINT ck_record_signature_part11_method CHECK (level <> 'part11' OR auth_method = 'credential_and_second_factor');
ALTER TABLE app.record_signature ADD CONSTRAINT fk_record_signature_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.record_signature ADD CONSTRAINT fk_record_signature_pack_record_id FOREIGN KEY (org_id, pack_record_id) REFERENCES app.pack_record (org_id, id);
ALTER TABLE app.record_signature ADD CONSTRAINT fk_record_signature_signer_user_id FOREIGN KEY (org_id, signer_user_id) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_record_signature_pack_record_id ON app.record_signature (org_id, pack_record_id, signed_at);
CREATE INDEX ix_record_signature_signer_user_id ON app.record_signature (org_id, signer_user_id);
ALTER TABLE app.record_signature ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.record_signature FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.record_signature AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.record_signature FROM PUBLIC;
GRANT SELECT, INSERT ON app.record_signature TO ww_app;
CREATE TRIGGER tg_a_record_signature_frozen BEFORE UPDATE OR DELETE ON app.record_signature FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.record_signature FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
-- K520 (D9 backstop with teeth): the signer is the person creating the row, never the system actor, and an active user of the organization.
-- A row of another organization than the context is left to the policy (42501), so the backstop never masks the isolation answer.
CREATE FUNCTION app.tg_record_signature_signer() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.org_id IS DISTINCT FROM NULLIF(current_setting('app.org_id', true), '')::uuid THEN
    RETURN NEW;
  END IF;
  IF NEW.signer_user_id IS DISTINCT FROM NEW.created_by THEN
    RAISE EXCEPTION 'record signature %: the signer must be the person recording it', NEW.id USING ERRCODE = 'WW001', CONSTRAINT = 'ck_record_signature_signer';
  END IF;
  IF NEW.signer_user_id = '01900000-0000-7000-8000-000000000001'::uuid THEN
    RAISE EXCEPTION 'record signature %: the system actor cannot sign', NEW.id USING ERRCODE = 'WW001', CONSTRAINT = 'ck_record_signature_signer';
  END IF;
  IF NOT EXISTS (SELECT 1 FROM app.app_user u WHERE u.org_id = NEW.org_id AND u.id = NEW.signer_user_id AND u.status = 'active') THEN
    RAISE EXCEPTION 'record signature %: the signer is not an active person of the organization', NEW.id USING ERRCODE = 'WW001', CONSTRAINT = 'ck_record_signature_signer';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_record_signature_signer BEFORE INSERT ON app.record_signature FOR EACH ROW EXECUTE FUNCTION app.tg_record_signature_signer();
