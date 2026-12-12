-- M097 (Run 9 round R4: PEN-29, PEN-30, PEN-32, PEN-33, PEN-39, PEN-40, AM-04, AM-14; Functional Spec Pack enablement R4, as ruled by Addendum
-- D13, D14, D18, D36, D40 and forks K526 to K531, K625). Additive only; no applied migration is edited (M001-M096 frozen).
-- 1. app.qualification (D13): scope (kind, reference, revision), role, basis, attestations, assessor, ended_on and the retraining flag;
--    "ended" is computed from ended_on (the stored status keeps its meaning). The assessor carries org_id in its key (RS isolation).
-- 2. app.qualification_requirement (D13, PEN-30, K527): the qualification types an asset class, work order template, checklist template,
--    permit template or record type needs; enforcement warn (default) or block; retired, never deleted.
-- 3. app.visibility_rule (D14, PEN-32): record-type (visible_only) and field (hide) rules naming a role; retired, never deleted.
-- 4. app.location_pack_flag (D18, PEN-40): pack flags on a location or a storeroom (exactly one target); cleared, never deleted.
-- 5. platform.pack_flag_definition.applies_to (asset, location or any; default asset).
-- 6. app.external_account (K526, D36, PEN-33): the external_read scope columns (role, sites, record types, record dates, expiry date); the
--    status trigger lets an administrator's extension reactivate an EXPIRED external_read account (K625); deactivated stays final.
-- 7. Custom fields widened to stock_location (K530); 8. reminder item type qualification (K529).
-- Locks: ALTER TABLE ADD COLUMN without defaults or with constant defaults (catalog-only, no rewrite); CHECK swaps take a brief ACCESS
-- EXCLUSIVE lock (added NOT VALID, validated after); new empty tables.

-- ---------------------------------------------------------------- 1. app.qualification (D13)
ALTER TABLE app.qualification ADD COLUMN scope_kind text CONSTRAINT ck_qualification_scope_kind CHECK (scope_kind IS NULL OR scope_kind IN ('document','pack_record','asset_class'));
ALTER TABLE app.qualification ADD COLUMN scope_ref_id uuid;
ALTER TABLE app.qualification ADD COLUMN scope_revision integer CONSTRAINT ck_qualification_scope_revision CHECK (scope_revision IS NULL OR scope_revision >= 1);
ALTER TABLE app.qualification ADD COLUMN role_code text CONSTRAINT ck_qualification_role_code CHECK (role_code IS NULL OR role_code IN ('authorized','affected','other'));
ALTER TABLE app.qualification ADD COLUMN basis jsonb CONSTRAINT ck_qualification_basis CHECK (basis IS NULL OR jsonb_typeof(basis) = 'object');
ALTER TABLE app.qualification ADD COLUMN attestations jsonb CONSTRAINT ck_qualification_attestations CHECK (attestations IS NULL OR jsonb_typeof(attestations) = 'array');
ALTER TABLE app.qualification ADD COLUMN assessor_user_id uuid;
ALTER TABLE app.qualification ADD COLUMN ended_on date;
ALTER TABLE app.qualification ADD COLUMN retraining_for_revision integer CONSTRAINT ck_qualification_retraining_for_revision CHECK (retraining_for_revision IS NULL OR retraining_for_revision >= 1);
-- a scope names its kind and target together; a document or procedure scope names its revision, an asset class scope has none
ALTER TABLE app.qualification ADD CONSTRAINT ck_qualification_scope_complete CHECK (
  (scope_kind IS NULL AND scope_ref_id IS NULL AND scope_revision IS NULL)
  OR (scope_kind IS NOT NULL AND scope_ref_id IS NOT NULL AND ((scope_kind = 'asset_class') = (scope_revision IS NULL))));
ALTER TABLE app.qualification ADD CONSTRAINT ck_qualification_ended_after_issued CHECK (ended_on IS NULL OR issued_on IS NULL OR ended_on >= issued_on);
ALTER TABLE app.qualification ADD CONSTRAINT fk_qualification_assessor_user_id FOREIGN KEY (org_id, assessor_user_id) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_qualification_assessor_user_id ON app.qualification (org_id, assessor_user_id) WHERE assessor_user_id IS NOT NULL;
CREATE INDEX ix_qualification_scope ON app.qualification (org_id, scope_kind, scope_ref_id, scope_revision) WHERE scope_kind IS NOT NULL;

-- ---------------------------------------------------------------- 2. app.qualification_requirement (D13, PEN-30)
CREATE TABLE app.qualification_requirement (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  subject_kind text CHECK (subject_kind IN ('asset_class','work_order_template','checklist_template','permit_template','record_type')) NOT NULL,
  subject_id uuid,
  subject_code text CHECK (subject_code IS NULL OR char_length(subject_code) BETWEEN 1 AND 100),
  qualification_type_id uuid NOT NULL,
  scope_kind text CHECK (scope_kind IS NULL OR scope_kind IN ('document','pack_record','asset_class')),
  scope_ref_id uuid,
  scope_revision integer CHECK (scope_revision IS NULL OR scope_revision >= 1),
  role_code text CHECK (role_code IS NULL OR role_code IN ('authorized','affected','other')),
  slot_code text CHECK (slot_code IS NULL OR char_length(slot_code) BETWEEN 1 AND 60),
  check_at text[] DEFAULT ARRAY['assignment','signing']::text[] CHECK (cardinality(check_at) BETWEEN 1 AND 2 AND check_at <@ ARRAY['assignment','signing']::text[]) NOT NULL,
  enforcement text DEFAULT 'warn' CHECK (enforcement IN ('warn','block')) NOT NULL,
  enforcement_reason text CHECK (enforcement_reason IS NULL OR char_length(btrim(enforcement_reason)) BETWEEN 3 AND 1000),
  retired_at timestamptz,
  retired_by uuid,
  retire_reason text CHECK (retire_reason IS NULL OR char_length(btrim(retire_reason)) BETWEEN 3 AND 1000),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.qualification_requirement ADD CONSTRAINT pk_qualification_requirement PRIMARY KEY (org_id, id);
-- a record type is named by its code, every other subject by its id
ALTER TABLE app.qualification_requirement ADD CONSTRAINT ck_qualification_requirement_subject CHECK (
  (subject_kind = 'record_type' AND subject_code IS NOT NULL AND subject_id IS NULL) OR (subject_kind <> 'record_type' AND subject_id IS NOT NULL AND subject_code IS NULL));
-- block needs its reason (PEN-30 spec 3.2)
ALTER TABLE app.qualification_requirement ADD CONSTRAINT ck_qualification_requirement_block_reason CHECK (enforcement <> 'block' OR enforcement_reason IS NOT NULL);
ALTER TABLE app.qualification_requirement ADD CONSTRAINT ck_qualification_requirement_retired CHECK ((retired_at IS NULL) = (retired_by IS NULL));
ALTER TABLE app.qualification_requirement ADD CONSTRAINT fk_qualification_requirement_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.qualification_requirement ADD CONSTRAINT fk_qualification_requirement_qualification_type_id FOREIGN KEY (org_id, qualification_type_id) REFERENCES app.qualification_type (org_id, id);
ALTER TABLE app.qualification_requirement ADD CONSTRAINT fk_qualification_requirement_retired_by FOREIGN KEY (org_id, retired_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_qualification_requirement_subject_id ON app.qualification_requirement (org_id, subject_kind, subject_id) WHERE subject_id IS NOT NULL;
CREATE INDEX ix_qualification_requirement_subject_code ON app.qualification_requirement (org_id, subject_kind, subject_code) WHERE subject_code IS NOT NULL;
CREATE INDEX ix_qualification_requirement_qualification_type_id ON app.qualification_requirement (org_id, qualification_type_id);
CREATE INDEX ix_qualification_requirement_retired_by ON app.qualification_requirement (org_id, retired_by) WHERE retired_by IS NOT NULL;
ALTER TABLE app.qualification_requirement ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.qualification_requirement FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.qualification_requirement AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.qualification_requirement FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.qualification_requirement TO ww_app;
CREATE TRIGGER tg_b_qualification_requirement_write_once BEFORE UPDATE ON app.qualification_requirement FOR EACH ROW EXECUTE FUNCTION app.tg_r3_write_once('retired_at', 'retired_by', 'retire_reason');
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.qualification_requirement FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.qualification_requirement FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.qualification_requirement FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.qualification_requirement FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'subject_kind', 'subject_id', 'subject_code', 'qualification_type_id', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 3. app.visibility_rule (D14, PEN-32)
CREATE TABLE app.visibility_rule (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  subject_kind text CHECK (subject_kind IN ('record_type','field')) NOT NULL,
  subject_code text CHECK (char_length(subject_code) BETWEEN 1 AND 100) NOT NULL,
  field_code text CHECK (field_code IS NULL OR char_length(field_code) BETWEEN 1 AND 100),
  role_id uuid,
  effect text CHECK (effect IN ('visible_only','hide')) NOT NULL,
  note text CHECK (note IS NULL OR char_length(btrim(note)) BETWEEN 1 AND 500),
  retired_at timestamptz,
  retired_by uuid,
  retire_reason text CHECK (retire_reason IS NULL OR char_length(btrim(retire_reason)) BETWEEN 3 AND 1000),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.visibility_rule ADD CONSTRAINT pk_visibility_rule PRIMARY KEY (org_id, id);
-- a record type rule is visible_only and names a role; a field rule hides one field
ALTER TABLE app.visibility_rule ADD CONSTRAINT ck_visibility_rule_shape CHECK (
  (subject_kind = 'record_type' AND effect = 'visible_only' AND field_code IS NULL AND role_id IS NOT NULL)
  OR (subject_kind = 'field' AND effect = 'hide' AND field_code IS NOT NULL));
ALTER TABLE app.visibility_rule ADD CONSTRAINT ck_visibility_rule_retired CHECK ((retired_at IS NULL) = (retired_by IS NULL));
ALTER TABLE app.visibility_rule ADD CONSTRAINT fk_visibility_rule_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.visibility_rule ADD CONSTRAINT fk_visibility_rule_role_id FOREIGN KEY (org_id, role_id) REFERENCES app.role (org_id, id);
ALTER TABLE app.visibility_rule ADD CONSTRAINT fk_visibility_rule_retired_by FOREIGN KEY (org_id, retired_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_visibility_rule_subject ON app.visibility_rule (org_id, subject_kind, subject_code) WHERE retired_at IS NULL;
CREATE INDEX ix_visibility_rule_role_id ON app.visibility_rule (org_id, role_id) WHERE role_id IS NOT NULL;
CREATE INDEX ix_visibility_rule_retired_by ON app.visibility_rule (org_id, retired_by) WHERE retired_by IS NOT NULL;
ALTER TABLE app.visibility_rule ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.visibility_rule FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.visibility_rule AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.visibility_rule FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.visibility_rule TO ww_app;
CREATE TRIGGER tg_b_visibility_rule_write_once BEFORE UPDATE ON app.visibility_rule FOR EACH ROW EXECUTE FUNCTION app.tg_r3_write_once('retired_at', 'retired_by', 'retire_reason');
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.visibility_rule FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.visibility_rule FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.visibility_rule FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.visibility_rule FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'subject_kind', 'role_id', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 4. app.location_pack_flag (D18, PEN-40, K530)
CREATE TABLE app.location_pack_flag (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  location_node_id uuid,
  stock_location_id uuid,
  pack_flag_definition_id uuid NOT NULL,
  note text CHECK (note IS NULL OR char_length(note) BETWEEN 1 AND 500),
  cleared_at timestamptz,
  cleared_by uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.location_pack_flag ADD CONSTRAINT pk_location_pack_flag PRIMARY KEY (org_id, id);
ALTER TABLE app.location_pack_flag ADD CONSTRAINT ck_location_pack_flag_one_target CHECK (num_nonnulls(location_node_id, stock_location_id) = 1);
ALTER TABLE app.location_pack_flag ADD CONSTRAINT ck_location_pack_flag_cleared CHECK ((cleared_at IS NULL) = (cleared_by IS NULL));
ALTER TABLE app.location_pack_flag ADD CONSTRAINT fk_location_pack_flag_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.location_pack_flag ADD CONSTRAINT fk_location_pack_flag_location_node_id FOREIGN KEY (org_id, location_node_id) REFERENCES app.location_node (org_id, id);
ALTER TABLE app.location_pack_flag ADD CONSTRAINT fk_location_pack_flag_stock_location_id FOREIGN KEY (org_id, stock_location_id) REFERENCES app.stock_location (org_id, id);
ALTER TABLE app.location_pack_flag ADD CONSTRAINT fk_location_pack_flag_pack_flag_definition_id FOREIGN KEY (pack_flag_definition_id) REFERENCES platform.pack_flag_definition (id);
ALTER TABLE app.location_pack_flag ADD CONSTRAINT fk_location_pack_flag_cleared_by FOREIGN KEY (org_id, cleared_by) REFERENCES app.app_user (org_id, id);
-- one live flag of a definition per target (a second set answers 409 through the unique index, never 500)
CREATE UNIQUE INDEX uq_location_pack_flag_live_location ON app.location_pack_flag (org_id, location_node_id, pack_flag_definition_id) WHERE cleared_at IS NULL AND location_node_id IS NOT NULL;
CREATE UNIQUE INDEX uq_location_pack_flag_live_stock ON app.location_pack_flag (org_id, stock_location_id, pack_flag_definition_id) WHERE cleared_at IS NULL AND stock_location_id IS NOT NULL;
CREATE INDEX ix_location_pack_flag_location_node_id ON app.location_pack_flag (org_id, location_node_id) WHERE location_node_id IS NOT NULL;
CREATE INDEX ix_location_pack_flag_stock_location_id ON app.location_pack_flag (org_id, stock_location_id) WHERE stock_location_id IS NOT NULL;
CREATE INDEX ix_location_pack_flag_pack_flag_definition_id ON app.location_pack_flag (pack_flag_definition_id);
CREATE INDEX ix_location_pack_flag_cleared_by ON app.location_pack_flag (org_id, cleared_by) WHERE cleared_by IS NOT NULL;
ALTER TABLE app.location_pack_flag ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.location_pack_flag FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.location_pack_flag AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.location_pack_flag FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.location_pack_flag TO ww_app;
CREATE TRIGGER tg_b_location_pack_flag_write_once BEFORE UPDATE ON app.location_pack_flag FOR EACH ROW EXECUTE FUNCTION app.tg_r3_write_once('cleared_at', 'cleared_by');
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.location_pack_flag FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.location_pack_flag FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.location_pack_flag FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.location_pack_flag FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'location_node_id', 'stock_location_id', 'pack_flag_definition_id', 'note', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 5. platform.pack_flag_definition.applies_to (D18)
ALTER TABLE platform.pack_flag_definition ADD COLUMN applies_to text NOT NULL DEFAULT 'asset' CONSTRAINT ck_pack_flag_definition_applies_to CHECK (applies_to IN ('asset','location','any'));

-- ---------------------------------------------------------------- 6. app.external_account: the external_read scope (K526, D36, PEN-33)
ALTER TABLE app.external_account ADD COLUMN role_id uuid;
ALTER TABLE app.external_account ADD COLUMN site_ids uuid[];
ALTER TABLE app.external_account ADD COLUMN record_type_codes text[];
ALTER TABLE app.external_account ADD COLUMN date_from date;
ALTER TABLE app.external_account ADD COLUMN date_to date;
ALTER TABLE app.external_account ADD COLUMN expires_on date;
ALTER TABLE app.external_account ADD CONSTRAINT ck_external_account_external_read_scope CHECK (kind <> 'external_read' OR (
  role_id IS NOT NULL AND cardinality(site_ids) >= 1 AND cardinality(record_type_codes) >= 1 AND date_from IS NOT NULL AND date_to IS NOT NULL
  AND date_from <= date_to AND expires_on IS NOT NULL));
ALTER TABLE app.external_account ADD CONSTRAINT fk_external_account_role_id FOREIGN KEY (org_id, role_id) REFERENCES app.role (org_id, id);
CREATE INDEX ix_external_account_role_id ON app.external_account (org_id, role_id) WHERE role_id IS NOT NULL;
-- RS isolation backstop: the role of an account is a role of the account's organization, checked before the row's other keys (a copy naming
-- another organization's role answers 23503 even when it also repeats a user); a row of another organization is left to the policy (42501)
CREATE FUNCTION app.tg_external_account_role_org() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.role_id IS NULL OR NEW.org_id IS DISTINCT FROM NULLIF(current_setting('app.org_id', true), '')::uuid THEN
    RETURN NEW;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM app.role r WHERE r.org_id = NEW.org_id AND r.id = NEW.role_id) THEN
    RAISE EXCEPTION 'external account %: role % is not a role of the organization', NEW.id, NEW.role_id USING ERRCODE = '23503', CONSTRAINT = 'fk_external_account_role_id';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_b_external_account_role_org BEFORE INSERT OR UPDATE OF role_id ON app.external_account FOR EACH ROW EXECUTE FUNCTION app.tg_external_account_role_org();
-- K625: expired and deactivated stay final, except that an administrator's extension (a later expiry and one more extension) reactivates an
-- expired external_read account on the same row; a sign-only account and a deactivated account never come back
CREATE OR REPLACE FUNCTION app.tg_external_account_status() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.status <> 'active' AND NEW.status IS DISTINCT FROM OLD.status THEN
    IF NOT (OLD.status = 'expired' AND NEW.status = 'active' AND OLD.kind = 'external_read' AND NEW.expires_at > OLD.expires_at
            AND NEW.extended_count > OLD.extended_count) THEN
      RAISE EXCEPTION 'external account %: % is final', NEW.id, OLD.status USING ERRCODE = 'WW001', CONSTRAINT = 'ck_external_account_status_final';
    END IF;
  END IF;
  RETURN NEW;
END $$;

-- ---------------------------------------------------------------- 7. custom fields on storerooms (K530)
ALTER TABLE app.custom_field_definition DROP CONSTRAINT custom_field_definition_applies_to_check;
ALTER TABLE app.custom_field_definition ADD CONSTRAINT custom_field_definition_applies_to_check CHECK (applies_to IN (
  'asset','location_node','stock_location',
  'work_order','work_request')) NOT VALID;
ALTER TABLE app.custom_field_definition VALIDATE CONSTRAINT custom_field_definition_applies_to_check;
ALTER TABLE app.custom_field_value DROP CONSTRAINT custom_field_value_record_type_check;
ALTER TABLE app.custom_field_value ADD CONSTRAINT custom_field_value_record_type_check CHECK (record_type IN (
  'asset','location_node','stock_location',
  'work_order','work_request')) NOT VALID;
ALTER TABLE app.custom_field_value VALIDATE CONSTRAINT custom_field_value_record_type_check;

-- ---------------------------------------------------------------- 8. reminder item type qualification (K529, WOM-11-AC3)
ALTER TABLE app.reminder_log DROP CONSTRAINT reminder_log_item_type_check;
ALTER TABLE app.reminder_log ADD CONSTRAINT reminder_log_item_type_check CHECK (
  item_type IN ('pm_instance','pm_cycle','clock','inspection','vendor_insurance_certificate','stock_lot','calibration_record','clock_hours_warning','clock_escalation','qualification')) NOT VALID;
ALTER TABLE app.reminder_log VALIDATE CONSTRAINT reminder_log_item_type_check;
