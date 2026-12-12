-- M110 (Run 9 round R7: PEN-48 to PEN-53, AM-09, AM-23, AM-25; Functional Spec Pack enablement R7, Addendum D23 to D30; grounding K6; migration
-- range M110 to M119; ALL R7 schema in this one migration, forks K719 and up). M001-M100 are frozen. Changes to existing tables are additive, or
-- relaxations that restate every earlier value:
--   app.clock_template: pack_id (uuid key to platform.pack, the permit_template convention, K6 A3; null = core, never blocks a switch-off);
--        tg_immutable_keys re-created with the earlier list ('code') plus pack_id (stamped by pack seed content at insert).
--   app.background_job_record: packet_cover (PEN-48: the record packet's cover choice; null = the default, a cover when a list applies).
--   app.visibility_rule: ck_visibility_rule_shape re-created with the two earlier shapes plus a record type hidden from a role (ruling K717:
--        the service accepts it for the core record type hold only).
-- New tables (org-owned conventions: composite key, UUIDv7 id, FORCE RLS ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no DELETE grant,
-- tg_bump_row_version, tg_reject_delete, tg_reject_truncate, tg_immutable_keys): packet_required_item (reference data, retired by
-- effective_to), export_protection, release_record, install_check_result and clock_check (append-only: UPDATE is granted so a statement
-- reaching no row answers 0 rows under RLS, and tg_reject_update refuses any row it would change, the K675 pattern).
-- export_protection holds no column that could carry key material, a fingerprint, a salt, a nonce or the signature (D24, RS export).
-- Functions (SECURITY DEFINER, pinned search path, read only, granted to ww_app): platform.migration_ids() (PEN-50 self-check) and
-- platform.upgrade_facts(text) (the ops upgrade log is ww_operator only, K6 A2: the outcome and finish time of the newest upgrade to a version).
-- Locks: ADD COLUMN without default (catalog only); the CHECK swap is added NOT VALID and validated after.

-- ================================================================ 1. app.packet_required_item (PEN-48, D1, D23: pack content materialized at switch-on)
CREATE TABLE app.packet_required_item (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  pack_id uuid NOT NULL,
  record_type text CHECK (record_type ~ '^[a-z][a-z0-9_]{0,99}$') NOT NULL,
  item_code text CHECK (item_code ~ '^[a-z][a-z0-9_]{0,99}$') NOT NULL,
  label text CHECK (char_length(btrim(label)) BETWEEN 1 AND 200) NOT NULL,
  item_kind text CHECK (item_kind IN ('document','certification','record','inspection','attachment_category')) NOT NULL,
  source_ref jsonb DEFAULT '{}'::jsonb CHECK (jsonb_typeof(source_ref) = 'object') NOT NULL,
  needs_valid_through boolean DEFAULT false NOT NULL,
  sort_order integer DEFAULT 0 CHECK (sort_order BETWEEN 0 AND 10000) NOT NULL,
  content_version_id uuid NOT NULL,
  effective_from date NOT NULL,
  effective_to date,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.packet_required_item ADD CONSTRAINT pk_packet_required_item PRIMARY KEY (org_id, id);
ALTER TABLE app.packet_required_item ADD CONSTRAINT ck_packet_required_item_range CHECK (effective_to IS NULL OR effective_to >= effective_from);
ALTER TABLE app.packet_required_item ADD CONSTRAINT fk_packet_required_item_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.packet_required_item ADD CONSTRAINT fk_packet_required_item_pack_id FOREIGN KEY (pack_id) REFERENCES platform.pack (id);
ALTER TABLE app.packet_required_item ADD CONSTRAINT fk_packet_required_item_content_version_id FOREIGN KEY (content_version_id) REFERENCES platform.pack_content_version (id);
-- one open row per organization, pack, record type and item code (a retired row keeps its effective_to)
CREATE UNIQUE INDEX ux_packet_required_item_open ON app.packet_required_item (org_id, pack_id, record_type, item_code) WHERE effective_to IS NULL;
CREATE INDEX ix_packet_required_item_record_type ON app.packet_required_item (org_id, record_type, sort_order);
CREATE INDEX ix_packet_required_item_pack_id ON app.packet_required_item (pack_id);
CREATE INDEX ix_packet_required_item_content_version_id ON app.packet_required_item (content_version_id);
ALTER TABLE app.packet_required_item ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.packet_required_item FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.packet_required_item AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.packet_required_item FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.packet_required_item TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.packet_required_item FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.packet_required_item FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.packet_required_item FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.packet_required_item FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'pack_id', 'record_type', 'item_code', 'item_kind', 'content_version_id', 'effective_from', 'created_at', 'created_by');

-- ================================================================ 2. app.export_protection (PEN-49, D24: one row per protected download; no key material)
CREATE TABLE app.export_protection (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  export_ref_kind text CHECK (export_ref_kind IN ('export_manifest','background_job')) NOT NULL,
  export_ref_id uuid NOT NULL,
  algorithm text CHECK (algorithm IN ('AES-256-GCM')) NOT NULL,
  kdf text CHECK (kdf IN ('none','PBKDF2-SHA256-600000')) NOT NULL,
  mac text CHECK (mac IN ('HMAC-SHA-256')) NOT NULL,
  manifest_sha256 text CHECK (manifest_sha256 ~ '^[0-9a-f]{64}$') NOT NULL,
  key_source text CHECK (key_source IN ('key','passphrase')) NOT NULL,
  frame_count integer CHECK (frame_count >= 1) NOT NULL,
  applied_by uuid NOT NULL,
  applied_at timestamptz DEFAULT now() NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.export_protection ADD CONSTRAINT pk_export_protection PRIMARY KEY (org_id, id);
ALTER TABLE app.export_protection ADD CONSTRAINT fk_export_protection_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.export_protection ADD CONSTRAINT fk_export_protection_applied_by FOREIGN KEY (org_id, applied_by) REFERENCES app.app_user (org_id, id);
-- export_ref_id names an audit.export_manifest or an app.background_job_record by kind (polymorphic, K6 A14): no key; the service resolves it
-- under the caller's tenant scope before the row is written
CREATE INDEX ix_export_protection_export_ref ON app.export_protection (org_id, export_ref_kind, export_ref_id);
CREATE INDEX ix_export_protection_applied_by ON app.export_protection (org_id, applied_by);
ALTER TABLE app.export_protection ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.export_protection FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.export_protection AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.export_protection FROM PUBLIC;
-- append-only: UPDATE is granted so a statement reaching no row answers 0 rows (RLS), and tg_reject_update refuses any row it would change
GRANT SELECT, INSERT, UPDATE ON app.export_protection TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.export_protection FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.export_protection FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.export_protection FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.export_protection FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.export_protection FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'export_ref_kind', 'export_ref_id', 'manifest_sha256', 'key_source', 'applied_by', 'applied_at', 'created_at', 'created_by');

-- ================================================================ 3. app.release_record (PEN-50, D23, K6 A1: copied per organization from the running build)
CREATE TABLE app.release_record (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  version text CHECK (char_length(version) BETWEEN 1 AND 40) NOT NULL,
  released_on date,
  build text CHECK (build IS NULL OR char_length(build) BETWEEN 1 AND 100),
  change_list jsonb DEFAULT '[]'::jsonb CHECK (jsonb_typeof(change_list) = 'array') NOT NULL,
  migration_list jsonb DEFAULT '[]'::jsonb CHECK (jsonb_typeof(migration_list) = 'array') NOT NULL,
  previous_version text CHECK (previous_version IS NULL OR char_length(previous_version) BETWEEN 1 AND 40),
  upgrade_outcome text CHECK (upgrade_outcome IN ('succeeded','failed','rolled_back')),
  upgrade_performed_at timestamptz,
  source text CHECK (source IN ('install','upgrade')) NOT NULL,
  recorded_at timestamptz DEFAULT now() NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.release_record ADD CONSTRAINT pk_release_record PRIMARY KEY (org_id, id);
ALTER TABLE app.release_record ADD CONSTRAINT fk_release_record_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
-- PEN-50-AC5: one record per organization and version (a second run or a second Worker is a no-op)
CREATE UNIQUE INDEX ux_release_record_version ON app.release_record (org_id, version);
CREATE INDEX ix_release_record_recorded_at ON app.release_record (org_id, recorded_at);
ALTER TABLE app.release_record ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.release_record FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.release_record AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.release_record FROM PUBLIC;
-- append-only: UPDATE is granted so a statement reaching no row answers 0 rows (RLS), and tg_reject_update refuses any row it would change
GRANT SELECT, INSERT, UPDATE ON app.release_record TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.release_record FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.release_record FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.release_record FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.release_record FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.release_record FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('version', 'source', 'created_at', 'created_by');

-- ================================================================ 4. app.install_check_result (PEN-50: the stored self-check; a new run is a new row)
CREATE TABLE app.install_check_result (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  release_record_id uuid NOT NULL,
  run_at timestamptz DEFAULT now() NOT NULL,
  trigger text CHECK (trigger IN ('install','upgrade','manual')) NOT NULL,
  run_by uuid,
  outcome text CHECK (outcome IN ('pass','warn','fail','error')) NOT NULL,
  checks jsonb DEFAULT '[]'::jsonb CHECK (jsonb_typeof(checks) = 'array') NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.install_check_result ADD CONSTRAINT pk_install_check_result PRIMARY KEY (org_id, id);
ALTER TABLE app.install_check_result ADD CONSTRAINT fk_install_check_result_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.install_check_result ADD CONSTRAINT fk_install_check_result_release_record_id FOREIGN KEY (org_id, release_record_id) REFERENCES app.release_record (org_id, id);
ALTER TABLE app.install_check_result ADD CONSTRAINT fk_install_check_result_run_by FOREIGN KEY (org_id, run_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_install_check_result_release_record_id ON app.install_check_result (org_id, release_record_id, run_at);
CREATE INDEX ix_install_check_result_run_at ON app.install_check_result (org_id, run_at);
CREATE INDEX ix_install_check_result_run_by ON app.install_check_result (org_id, run_by) WHERE run_by IS NOT NULL;
ALTER TABLE app.install_check_result ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.install_check_result FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.install_check_result AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.install_check_result FROM PUBLIC;
-- append-only: UPDATE is granted so a statement reaching no row answers 0 rows (RLS), and tg_reject_update refuses any row it would change
GRANT SELECT, INSERT, UPDATE ON app.install_check_result TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.install_check_result FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.install_check_result FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.install_check_result FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.install_check_result FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.install_check_result FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'release_record_id', 'run_at', 'trigger', 'outcome', 'checks', 'created_at', 'created_by');

-- ================================================================ 5. app.clock_check (PEN-51, D23, DE4: the host clock against the database clock; never adjusts a stored time)
CREATE TABLE app.clock_check (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  checked_at timestamptz NOT NULL,
  host_clock_at timestamptz NOT NULL,
  db_clock_at timestamptz NOT NULL,
  host_offset_ms bigint NOT NULL,
  round_trip_ms integer CHECK (round_trip_ms >= 0) NOT NULL,
  provider_name text CHECK (provider_name IS NULL OR provider_name ~ '^[a-z][a-z0-9_]{0,39}$'),
  provider_offset_ms bigint,
  tolerance_ms bigint CHECK (tolerance_ms >= 0) NOT NULL,
  outcome text CHECK (outcome IN ('ok','drift','provider_unavailable')) NOT NULL,
  check_basis text CHECK (check_basis IN ('database','database_and_provider')) NOT NULL,
  episode_id uuid,
  notified boolean DEFAULT false NOT NULL,
  run_by uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.clock_check ADD CONSTRAINT pk_clock_check PRIMARY KEY (org_id, id);
ALTER TABLE app.clock_check ADD CONSTRAINT ck_clock_check_episode CHECK (episode_id IS NOT NULL OR (outcome <> 'drift' AND NOT notified));
ALTER TABLE app.clock_check ADD CONSTRAINT fk_clock_check_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.clock_check ADD CONSTRAINT fk_clock_check_run_by FOREIGN KEY (org_id, run_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_clock_check_checked_at ON app.clock_check (org_id, checked_at);
CREATE INDEX ix_clock_check_episode_id ON app.clock_check (org_id, episode_id) WHERE episode_id IS NOT NULL;
CREATE INDEX ix_clock_check_run_by ON app.clock_check (org_id, run_by) WHERE run_by IS NOT NULL;
ALTER TABLE app.clock_check ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.clock_check FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.clock_check AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.clock_check FROM PUBLIC;
-- append-only: UPDATE is granted so a statement reaching no row answers 0 rows (RLS), and tg_reject_update refuses any row it would change
GRANT SELECT, INSERT, UPDATE ON app.clock_check TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.clock_check FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.clock_check FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.clock_check FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.clock_check FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.clock_check FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'checked_at', 'host_clock_at', 'db_clock_at', 'host_offset_ms', 'outcome', 'check_basis', 'created_at', 'created_by');

-- ================================================================ 6. app.clock_template.pack_id (PEN-52, T7; K6 A3: the permit_template uuid convention)
ALTER TABLE app.clock_template ADD COLUMN pack_id uuid;
ALTER TABLE app.clock_template ADD CONSTRAINT fk_clock_template_pack_id FOREIGN KEY (pack_id) REFERENCES platform.pack (id);
CREATE INDEX ix_clock_template_pack_id ON app.clock_template (pack_id) WHERE pack_id IS NOT NULL;
DROP TRIGGER tg_immutable_keys ON app.clock_template;
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.clock_template FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('code', 'pack_id');

-- ================================================================ 7. app.background_job_record.packet_cover (PEN-48: cover false keeps the packet as before)
ALTER TABLE app.background_job_record ADD COLUMN packet_cover boolean;

-- ================================================================ 8. app.visibility_rule shape (ruling K717: a record type hidden from a role)
ALTER TABLE app.visibility_rule DROP CONSTRAINT ck_visibility_rule_shape;
ALTER TABLE app.visibility_rule ADD CONSTRAINT ck_visibility_rule_shape CHECK (
  (subject_kind = 'record_type' AND effect = 'visible_only' AND field_code IS NULL AND role_id IS NOT NULL)
  OR (subject_kind = 'record_type' AND effect = 'hide' AND field_code IS NULL AND role_id IS NOT NULL)
  OR (subject_kind = 'field' AND effect = 'hide' AND field_code IS NOT NULL)) NOT VALID;
ALTER TABLE app.visibility_rule VALIDATE CONSTRAINT ck_visibility_rule_shape;

-- ================================================================ 9. functions (PEN-50 self-check; K6 A2)
CREATE FUNCTION platform.migration_ids() RETURNS SETOF text LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog, platform, pg_temp AS $$
  SELECT h."MigrationId"::text FROM platform.__ef_migrations_history h ORDER BY 1
$$;
REVOKE ALL ON FUNCTION platform.migration_ids() FROM PUBLIC;
GRANT EXECUTE ON FUNCTION platform.migration_ids() TO ww_app;

-- the newest ops upgrade row to a version (outcome and finish time only; the log itself stays ww_operator only)
CREATE FUNCTION platform.upgrade_facts(p_version text) RETURNS TABLE (outcome text, finished_at timestamptz)
  LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog, platform, pg_temp AS $$
  SELECT u.outcome, u.finished_at FROM platform.upgrade_record u WHERE u.to_version = p_version ORDER BY u.finished_at DESC NULLS LAST, u.id DESC LIMIT 1
$$;
REVOKE ALL ON FUNCTION platform.upgrade_facts(text) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION platform.upgrade_facts(text) TO ww_app;
