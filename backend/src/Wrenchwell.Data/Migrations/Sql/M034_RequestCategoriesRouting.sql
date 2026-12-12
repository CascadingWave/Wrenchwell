-- M034 (Run 3 round R2b: WRQ-10, WRQ-11, WOM-01, WOM-40; Functional Spec Requests v1 sections 4.1 and 14, Work Orders v1
-- sections 7.1 and 7.6; R2b contract forks F33, F34, F37, F38). Additive only; M001-M033 are not edited.
-- Five tenant-owned tables, each with composite primary key (org_id, id), UUIDv7 ids, RLS ENABLE + FORCE with
-- ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no DELETE grant, tg_bump_row_version, tg_reject_delete (WW002),
-- tg_reject_truncate and tg_immutable_keys, the common audit columns, client_time and device_id. Every foreign key carries
-- org_id.
-- 1. app.request_category (F33): a request category of the organization. system_code 'other' marks the locked seed
--    ("Other"), unique per organization, immutable and never inactive (ck_request_category_system_active). The name is
--    unique among active categories (case and outer spaces ignored). current_version names the category's current form
--    version through a DEFERRABLE INITIALLY DEFERRED key (fk_request_category_current_version), so a category and its
--    version 1 insert in one transaction and a new version and the pointer move together.
-- 2. app.request_category_version (F33): one form version of a category (fields jsonb array), unique per category and
--    version. Append-only: ww_app SELECT and INSERT; tg_reject_update stops every role (WW001). Editing the fields of a
--    category writes a new version; a stored version is never changed.
-- 3. app.request_routing_rule (F34): a routing rule of one site: category and/or location subtree -> team. At least one of
--    category and location (the site-wide route is the site queue); one active rule per (site, category, location)
--    (NULLS NOT DISTINCT). Retired rules stay (active false, retired_at set). Rule changes never re-route existing requests
--    (service rule).
-- 4. app.request_site_queue (F34): the default queue (team) of one site, unique per site.
-- 5. app.custom_field_type_requirement (F38): a work order custom field required for one work order type at create,
--    start or closeout (default closeout); one active row per (definition, type); replaced rows are deactivated.
-- 6. app.work_request gains routing_reason (additive) and its category foreign keys (NOT VALID, then VALIDATE): category_id
--    -> request_category, and (category_id, category_form_version) -> request_category_version (the version the request
--    was captured under exists in that category; DEFERRABLE INITIALLY DEFERRED, checked at commit, so the order of the
--    inserts inside one transaction does not matter); ck_work_request_category_version: both set or both null.
-- 7. app.work_order: source joins the immutable keys (F37). The M030 trigger tg_immutable_keys is re-created with the
--    extended column list (same name, so the firing order is unchanged).
-- The per-organization category seeds (Electrical, Plumbing or leak, Heating and cooling, Equipment fault, Building or
-- structure, Other) come from the Config module baseline (ConfigBaseline.EnsureRequestCategoriesAsync, baseline-config.json
-- requestCategories) for new organizations at provisioning and for existing ones by the release upgrade
-- (TenantBaselineUpgrades), not here: a migration runs without an organization context and the tables force RLS.
-- The rule workorders.custom_fields_max is seeded by SystemSeeder from system-seed.json (rule set workorders.custom_fields).

CREATE TABLE app.request_category (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  name text CHECK (char_length(name) BETWEEN 1 AND 100) NOT NULL,
  system_code text CHECK (system_code IS NULL OR system_code IN ('other')),
  active boolean DEFAULT true NOT NULL,
  default_team_id uuid,
  sort_order integer DEFAULT 0 CHECK (sort_order >= 0) NOT NULL,
  current_version integer DEFAULT 1 CHECK (current_version >= 1) NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100)
);
ALTER TABLE app.request_category ADD CONSTRAINT pk_request_category PRIMARY KEY (org_id, id);
ALTER TABLE app.request_category ADD CONSTRAINT ck_request_category_system_active CHECK (system_code IS NULL OR active);
ALTER TABLE app.request_category ADD CONSTRAINT fk_request_category_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.request_category ADD CONSTRAINT fk_request_category_default_team_id FOREIGN KEY (org_id, default_team_id) REFERENCES app.team (org_id, id);
CREATE UNIQUE INDEX ux_request_category_system_code ON app.request_category (org_id, system_code) WHERE system_code IS NOT NULL;
CREATE UNIQUE INDEX ux_request_category_name_active ON app.request_category (org_id, lower(btrim(name))) WHERE active;
CREATE INDEX ix_request_category_default_team_id ON app.request_category (org_id, default_team_id) WHERE default_team_id IS NOT NULL;
CREATE INDEX ix_request_category_sort ON app.request_category (org_id, active, sort_order);
ALTER TABLE app.request_category ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.request_category FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.request_category AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.request_category FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.request_category TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.request_category FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.request_category FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.request_category FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.request_category FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('system_code', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 2. request_category_version (append-only)
CREATE TABLE app.request_category_version (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  category_id uuid NOT NULL,
  version integer CHECK (version >= 1) NOT NULL,
  fields jsonb DEFAULT '[]'::jsonb NOT NULL,
  note text CHECK (note IS NULL OR char_length(note) BETWEEN 1 AND 500),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100)
);
ALTER TABLE app.request_category_version ADD CONSTRAINT pk_request_category_version PRIMARY KEY (org_id, id);
ALTER TABLE app.request_category_version ADD CONSTRAINT uq_request_category_version UNIQUE (org_id, category_id, version);
ALTER TABLE app.request_category_version ADD CONSTRAINT ck_request_category_version_fields CHECK (jsonb_typeof(fields) = 'array');
ALTER TABLE app.request_category_version ADD CONSTRAINT fk_request_category_version_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.request_category_version ADD CONSTRAINT fk_request_category_version_category_id FOREIGN KEY (org_id, category_id) REFERENCES app.request_category (org_id, id);
ALTER TABLE app.request_category_version ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.request_category_version FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.request_category_version AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.request_category_version FROM PUBLIC;
GRANT SELECT, INSERT ON app.request_category_version TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.request_category_version FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.request_category_version FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.request_category_version FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.request_category_version FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('category_id', 'version');
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.request_category_version FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();

-- the category's current version is one of its own versions; checked at commit (the category row comes first)
ALTER TABLE app.request_category ADD CONSTRAINT fk_request_category_current_version FOREIGN KEY (org_id, id, current_version) REFERENCES app.request_category_version (org_id, category_id, version) DEFERRABLE INITIALLY DEFERRED;

-- ---------------------------------------------------------------- 3. request_routing_rule
CREATE TABLE app.request_routing_rule (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  site_id uuid NOT NULL,
  category_id uuid,
  location_id uuid,
  team_id uuid NOT NULL,
  active boolean DEFAULT true NOT NULL,
  retired_at timestamptz,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100)
);
ALTER TABLE app.request_routing_rule ADD CONSTRAINT pk_request_routing_rule PRIMARY KEY (org_id, id);
ALTER TABLE app.request_routing_rule ADD CONSTRAINT ck_request_routing_rule_match CHECK (num_nonnulls(category_id, location_id) >= 1);
ALTER TABLE app.request_routing_rule ADD CONSTRAINT ck_request_routing_rule_retired CHECK (active = (retired_at IS NULL));
ALTER TABLE app.request_routing_rule ADD CONSTRAINT fk_request_routing_rule_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.request_routing_rule ADD CONSTRAINT fk_request_routing_rule_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.request_routing_rule ADD CONSTRAINT fk_request_routing_rule_category_id FOREIGN KEY (org_id, category_id) REFERENCES app.request_category (org_id, id);
ALTER TABLE app.request_routing_rule ADD CONSTRAINT fk_request_routing_rule_location_id FOREIGN KEY (org_id, location_id) REFERENCES app.location_node (org_id, id);
ALTER TABLE app.request_routing_rule ADD CONSTRAINT fk_request_routing_rule_team_id FOREIGN KEY (org_id, team_id) REFERENCES app.team (org_id, id);
CREATE UNIQUE INDEX ux_request_routing_rule_active ON app.request_routing_rule (org_id, site_id, category_id, location_id) NULLS NOT DISTINCT WHERE active;
CREATE INDEX ix_request_routing_rule_site ON app.request_routing_rule (org_id, site_id) WHERE active;
CREATE INDEX ix_request_routing_rule_category_id ON app.request_routing_rule (org_id, category_id) WHERE category_id IS NOT NULL;
CREATE INDEX ix_request_routing_rule_location_id ON app.request_routing_rule (org_id, location_id) WHERE location_id IS NOT NULL;
CREATE INDEX ix_request_routing_rule_team_id ON app.request_routing_rule (org_id, team_id);
ALTER TABLE app.request_routing_rule ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.request_routing_rule FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.request_routing_rule AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.request_routing_rule FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.request_routing_rule TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.request_routing_rule FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.request_routing_rule FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.request_routing_rule FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.request_routing_rule FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('site_id', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 4. request_site_queue
CREATE TABLE app.request_site_queue (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  site_id uuid NOT NULL,
  team_id uuid NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100)
);
ALTER TABLE app.request_site_queue ADD CONSTRAINT pk_request_site_queue PRIMARY KEY (org_id, id);
ALTER TABLE app.request_site_queue ADD CONSTRAINT uq_request_site_queue_site UNIQUE (org_id, site_id);
ALTER TABLE app.request_site_queue ADD CONSTRAINT fk_request_site_queue_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.request_site_queue ADD CONSTRAINT fk_request_site_queue_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.request_site_queue ADD CONSTRAINT fk_request_site_queue_team_id FOREIGN KEY (org_id, team_id) REFERENCES app.team (org_id, id);
CREATE INDEX ix_request_site_queue_team_id ON app.request_site_queue (org_id, team_id);
ALTER TABLE app.request_site_queue ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.request_site_queue FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.request_site_queue AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.request_site_queue FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.request_site_queue TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.request_site_queue FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.request_site_queue FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.request_site_queue FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.request_site_queue FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('site_id', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 5. custom_field_type_requirement
CREATE TABLE app.custom_field_type_requirement (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  definition_id uuid NOT NULL,
  type_value_id uuid NOT NULL,
  required_at text DEFAULT 'closeout' CHECK (required_at IN ('create','start','closeout')) NOT NULL,
  active boolean DEFAULT true NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100)
);
ALTER TABLE app.custom_field_type_requirement ADD CONSTRAINT pk_custom_field_type_requirement PRIMARY KEY (org_id, id);
ALTER TABLE app.custom_field_type_requirement ADD CONSTRAINT fk_custom_field_type_requirement_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.custom_field_type_requirement ADD CONSTRAINT fk_custom_field_type_requirement_definition_id FOREIGN KEY (org_id, definition_id) REFERENCES app.custom_field_definition (org_id, id);
ALTER TABLE app.custom_field_type_requirement ADD CONSTRAINT fk_custom_field_type_requirement_type_value_id FOREIGN KEY (org_id, type_value_id) REFERENCES app.config_list_value (org_id, id);
CREATE UNIQUE INDEX ux_custom_field_type_requirement_active ON app.custom_field_type_requirement (org_id, definition_id, type_value_id) WHERE active;
CREATE INDEX ix_custom_field_type_requirement_type ON app.custom_field_type_requirement (org_id, type_value_id) WHERE active;
ALTER TABLE app.custom_field_type_requirement ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.custom_field_type_requirement FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.custom_field_type_requirement AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.custom_field_type_requirement FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.custom_field_type_requirement TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.custom_field_type_requirement FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.custom_field_type_requirement FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.custom_field_type_requirement FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.custom_field_type_requirement FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('definition_id', 'type_value_id', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 6. work_request routing and category keys (additive)
ALTER TABLE app.work_request ADD COLUMN routing_reason text CHECK (routing_reason IS NULL OR char_length(routing_reason) BETWEEN 1 AND 200);
ALTER TABLE app.work_request ADD CONSTRAINT ck_work_request_category_version CHECK ((category_id IS NULL) = (category_form_version IS NULL)) NOT VALID;
ALTER TABLE app.work_request VALIDATE CONSTRAINT ck_work_request_category_version;
ALTER TABLE app.work_request ADD CONSTRAINT fk_work_request_category_id FOREIGN KEY (org_id, category_id) REFERENCES app.request_category (org_id, id) NOT VALID;
ALTER TABLE app.work_request VALIDATE CONSTRAINT fk_work_request_category_id;
ALTER TABLE app.work_request ADD CONSTRAINT fk_work_request_category_version FOREIGN KEY (org_id, category_id, category_form_version) REFERENCES app.request_category_version (org_id, category_id, version) DEFERRABLE INITIALLY DEFERRED NOT VALID;
ALTER TABLE app.work_request VALIDATE CONSTRAINT fk_work_request_category_version;
CREATE INDEX ix_work_request_category ON app.work_request (org_id, category_id, category_form_version) WHERE category_id IS NOT NULL;

-- ---------------------------------------------------------------- 7. work_order source immutable (F37)
DROP TRIGGER tg_immutable_keys ON app.work_order;
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_order FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('number', 'qr_code', 'source', 'created_at', 'created_by');
