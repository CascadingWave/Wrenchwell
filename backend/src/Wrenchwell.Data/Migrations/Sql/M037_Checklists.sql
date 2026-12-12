-- M037 (Run 3 round R4a: WOM-13, WOM-14, WOM-48, WOM-01 template path; Functional Spec Checklists v1 sections 3, 4.1, 5, 8
-- (definition fields only), 9; R4a contract forks F54, F55 and F58). Additive only; M001-M036 are not edited.
-- Twelve tenant-owned tables, each with composite primary key (org_id, id), UUIDv7 ids, RLS ENABLE + FORCE with
-- ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no DELETE grant, tg_bump_row_version, tg_reject_delete (WW002),
-- tg_reject_truncate and tg_immutable_keys, the common audit columns. Every foreign key carries org_id, so a row only ever
-- references rows of its own organization. Nothing is deleted: a template is withdrawn, a draft abandoned, a removed draft
-- step or safety item carries removed_at, a work order or permit template is retired.
-- Template model (configuration):
-- 1. app.checklist_template: name unique per organization among active templates; kind checklist or inspection (immutable);
--    an inspection template always produces_inspection_record; current_version_id is the published version a new order
--    copies (null until the first publish), and must be a version of the same template (composite key).
-- 2. app.checklist_template_version: version_no unique per template; state draft, published, superseded, abandoned. One
--    open draft per template, one published version per template (partial unique indexes). tg_checklist_version_frozen
--    (WW001): a published version is frozen (the only change is published -> superseded), superseded and abandoned
--    versions never change, a draft moves only to published or abandoned.
-- 3. app.checklist_template_step: the step definitions of a version. step_type CHECK in the six types of F55 (check,
--    number, text, photo, signature, pick_list); the type fields are allowed only on their type (number: unit_id from the
--    Meter unit list, min_value <= max_value, meter_id; text: max_length; photo: min_count, allow_before_after;
--    signature: meaning_id from the Signature meaning list, signer_role_id; pick_list: choices jsonb array of
--    {value, label, fails}); on_fail none, follow_up, notify or follow_up_and_notify; block_mode only on before_start
--    steps. Publish validation (TV3) is the service's; the database refuses only what is never valid.
-- 4. app.checklist_template_safety_item: hazard, ppe (ppe_value_id from the PPE item list), permit (permit_template_id),
--    loto (document_revision_id: the pinned procedure revision, REUSE app.document_revision).
--    tg_checklist_version_child_frozen (WW001) on steps and safety items: no insert or update unless the version is a draft.
-- 5. app.checklist_template_attachment: the template is offered (or attached when auto_attach) for a work order type
--    value, an asset class or an asset; exactly one typed target column, matching target_kind; one active rule per
--    template and target.
-- 6. app.work_order_template (W9; WOM-01 template path): the prefill of "Start from template"; name unique among active.
-- 7. app.permit_template (definition only; work_order_permit is R4b): legally_required (hard stop) or internal; pack_id
--    null for organization templates. Retiring keeps history; name unique among active.
-- Work order children (copy at creation, D7):
-- 8. app.work_order_step: a full snapshot of the step definition (source_template_id, source_version_id, source_step_id
--    must belong together, composite keys) and the result. The snapshot columns are immutable (WW003). result pending,
--    passed, failed, done, skipped, not_applicable, nothing_found; passed and nothing_found only on check steps, done never
--    on check steps; a non-pending result carries who, occurred and recorded time; a skip carries its reason; a done
--    number step carries value and unit; out_of_tolerance only on number steps. tg_work_order_step_guard (WW001): a result
--    never returns to pending; follow_up_work_order_id is set once. One copy per order, asset line and source step
--    (NULLS NOT DISTINCT). tg_work_order_child_sealed (WW001): sealed when the order is closed.
-- 9. app.work_order_safety_item: the snapshot of the template safety items (origin template) and of later additions
--    (asset_class, planner; R4b); legally_required snapshot of a permit item. Sealed with the order.
-- 10. app.work_order_origin_step: the parent order and failed step a follow-up order came from (ST6, 7.4); one follow-up per
--    parent step (idempotent); insert-only (tg_reject_update); sealed with the follow-up order.
-- Inspection records (WOM-48, regulated):
-- 11. app.inspection_record: one per asset line and checklist run (version) while recorded. tg_inspection_record_frozen
--    (WW001): append-only except the supersede link (state recorded -> superseded with superseded_by and superseded_at);
--    a superseded record never changes. fk_inspection_record_superseded_by is DEFERRABLE INITIALLY DEFERRED so IN2 marks
--    the old record (naming the new id) before inserting the new one (supersedes_id links back). Sealed with the order.
-- 12. app.inspection_reading: one per record and step (snapshot of label, type, result, value as typed, unrounded number,
--    unit and tolerance); insert-only (tg_reject_update).
-- Existing tables (additive): app.work_order_asset gains uq_work_order_asset_order_line (org_id, work_order_id, id) so
-- children can name an asset line of their own order; app.work_order gains work_order_template_id (F60, source template;
-- immutable, tg_immutable_keys re-created as in M034) and the foreign keys its M030 comment deferred
-- (parent_work_order_id; parent_work_order_id + parent_step_id to a step of the parent order); app.work_order_attachment
-- step_id gains its foreign key (a step of the same order).
-- Retention record types (inspection_record regulated, inspection_reading following it; work_order_step,
-- work_order_safety_item and work_order_origin_step following work_order), the PPE item and Signature meaning lists and the
-- notification types are seeded by SystemSeeder and ConfigBaseline, not here.

-- ---------------------------------------------------------------- 1. checklist_template
CREATE TABLE app.checklist_template (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  name text CHECK (char_length(btrim(name)) BETWEEN 1 AND 200) NOT NULL,
  kind text DEFAULT 'checklist' CHECK (kind IN ('checklist','inspection')) NOT NULL,
  description text CHECK (description IS NULL OR char_length(description) BETWEEN 1 AND 2000),
  produces_inspection_record boolean DEFAULT false NOT NULL,
  regulated boolean DEFAULT false NOT NULL,
  current_version_id uuid,
  status text DEFAULT 'active' CHECK (status IN ('active','withdrawn')) NOT NULL,
  withdrawn_at timestamptz,
  withdrawn_by uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.checklist_template ADD CONSTRAINT pk_checklist_template PRIMARY KEY (org_id, id);
ALTER TABLE app.checklist_template ADD CONSTRAINT ck_checklist_template_inspection CHECK (kind <> 'inspection' OR produces_inspection_record);
ALTER TABLE app.checklist_template ADD CONSTRAINT ck_checklist_template_withdrawn CHECK ((status = 'withdrawn') = (withdrawn_at IS NOT NULL) AND (withdrawn_at IS NULL) = (withdrawn_by IS NULL));
ALTER TABLE app.checklist_template ADD CONSTRAINT fk_checklist_template_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.checklist_template ADD CONSTRAINT fk_checklist_template_withdrawn_by FOREIGN KEY (org_id, withdrawn_by) REFERENCES app.app_user (org_id, id);
CREATE UNIQUE INDEX ux_checklist_template_name ON app.checklist_template (org_id, lower(btrim(name))) WHERE status = 'active';
CREATE INDEX ix_checklist_template_kind_status ON app.checklist_template (org_id, kind, status);
CREATE INDEX ix_checklist_template_withdrawn_by ON app.checklist_template (org_id, withdrawn_by) WHERE withdrawn_by IS NOT NULL;
ALTER TABLE app.checklist_template ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.checklist_template FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.checklist_template AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.checklist_template FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.checklist_template TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.checklist_template FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.checklist_template FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.checklist_template FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.checklist_template FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('kind', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 2. checklist_template_version
CREATE TABLE app.checklist_template_version (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  template_id uuid NOT NULL,
  version_no integer CHECK (version_no >= 1) NOT NULL,
  state text DEFAULT 'draft' CHECK (state IN ('draft','published','superseded','abandoned')) NOT NULL,
  change_note text CHECK (change_note IS NULL OR char_length(change_note) BETWEEN 1 AND 1000),
  published_by uuid,
  published_at timestamptz,
  superseded_at timestamptz,
  abandoned_by uuid,
  abandoned_at timestamptz,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.checklist_template_version ADD CONSTRAINT pk_checklist_template_version PRIMARY KEY (org_id, id);
ALTER TABLE app.checklist_template_version ADD CONSTRAINT uq_checklist_template_version_no UNIQUE (org_id, template_id, version_no);
ALTER TABLE app.checklist_template_version ADD CONSTRAINT uq_checklist_template_version_template UNIQUE (org_id, template_id, id);
ALTER TABLE app.checklist_template_version ADD CONSTRAINT ck_checklist_template_version_published CHECK ((state IN ('published','superseded')) = (published_at IS NOT NULL) AND (published_at IS NULL) = (published_by IS NULL));
ALTER TABLE app.checklist_template_version ADD CONSTRAINT ck_checklist_template_version_superseded CHECK ((state = 'superseded') = (superseded_at IS NOT NULL));
ALTER TABLE app.checklist_template_version ADD CONSTRAINT ck_checklist_template_version_abandoned CHECK ((state = 'abandoned') = (abandoned_at IS NOT NULL) AND (abandoned_at IS NULL) = (abandoned_by IS NULL));
ALTER TABLE app.checklist_template_version ADD CONSTRAINT fk_checklist_template_version_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.checklist_template_version ADD CONSTRAINT fk_checklist_template_version_template_id FOREIGN KEY (org_id, template_id) REFERENCES app.checklist_template (org_id, id);
ALTER TABLE app.checklist_template_version ADD CONSTRAINT fk_checklist_template_version_published_by FOREIGN KEY (org_id, published_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.checklist_template_version ADD CONSTRAINT fk_checklist_template_version_abandoned_by FOREIGN KEY (org_id, abandoned_by) REFERENCES app.app_user (org_id, id);
-- TV1: one open draft per template; one published (current) version per template
CREATE UNIQUE INDEX ux_checklist_template_version_draft ON app.checklist_template_version (org_id, template_id) WHERE state = 'draft';
CREATE UNIQUE INDEX ux_checklist_template_version_published ON app.checklist_template_version (org_id, template_id) WHERE state = 'published';
CREATE INDEX ix_checklist_template_version_published_by ON app.checklist_template_version (org_id, published_by) WHERE published_by IS NOT NULL;
CREATE INDEX ix_checklist_template_version_abandoned_by ON app.checklist_template_version (org_id, abandoned_by) WHERE abandoned_by IS NOT NULL;
ALTER TABLE app.checklist_template_version ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.checklist_template_version FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.checklist_template_version AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.checklist_template_version FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.checklist_template_version TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.checklist_template_version FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.checklist_template_version FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.checklist_template_version FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.checklist_template_version FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('template_id', 'version_no', 'created_at', 'created_by');

-- the current (published) version of a template is a version of that template
ALTER TABLE app.checklist_template ADD CONSTRAINT fk_checklist_template_current_version_id FOREIGN KEY (org_id, id, current_version_id) REFERENCES app.checklist_template_version (org_id, template_id, id);
CREATE INDEX ix_checklist_template_current_version_id ON app.checklist_template (org_id, current_version_id) WHERE current_version_id IS NOT NULL;

-- spec 2.1 and 4.2: a published version is frozen (only published -> superseded); superseded and abandoned never change;
-- a draft moves only to published or abandoned (TV3, TV4)
CREATE FUNCTION app.tg_checklist_version_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE keep text[] := ARRAY['state','superseded_at','row_version','updated_at','updated_by'];
BEGIN
  IF OLD.state IN ('superseded','abandoned') THEN
    RAISE EXCEPTION 'checklist template version % is % and cannot change', OLD.id, OLD.state USING ERRCODE = 'WW001';
  END IF;
  IF OLD.state = 'published' THEN
    IF NEW.state <> 'superseded' OR (to_jsonb(NEW) - keep) IS DISTINCT FROM (to_jsonb(OLD) - keep) THEN
      RAISE EXCEPTION 'checklist template version % is published and frozen; make a new version', OLD.id USING ERRCODE = 'WW001';
    END IF;
    RETURN NEW;
  END IF;
  IF NEW.state NOT IN ('draft','published','abandoned') THEN
    RAISE EXCEPTION 'a draft checklist template version cannot move to %', NEW.state USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_checklist_version_frozen BEFORE UPDATE ON app.checklist_template_version
  FOR EACH ROW EXECUTE FUNCTION app.tg_checklist_version_frozen();

-- the steps and safety items of a version change only while it is a draft (WW001). The version row is read FOR SHARE so
-- a publish committing at the same moment is serialized with the child write. A version the session cannot see (another
-- organization) is left to row-level security and the foreign key.
CREATE FUNCTION app.tg_checklist_version_child_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE version_state text;
BEGIN
  SELECT v.state INTO version_state FROM app.checklist_template_version v WHERE v.org_id = NEW.org_id AND v.id = NEW.version_id FOR SHARE;
  IF version_state IS NOT NULL AND version_state <> 'draft' THEN
    RAISE EXCEPTION 'checklist template version % is %; its % rows cannot change (make a new version)', NEW.version_id, version_state, TG_TABLE_NAME USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;

-- ---------------------------------------------------------------- 7. permit_template (before the safety items that name it)
CREATE TABLE app.permit_template (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  name text CHECK (char_length(btrim(name)) BETWEEN 1 AND 200) NOT NULL,
  legally_required boolean DEFAULT false NOT NULL,
  validity_hours integer CHECK (validity_hours IS NULL OR validity_hours BETWEEN 1 AND 8784),
  requires_number boolean DEFAULT false NOT NULL,
  active boolean DEFAULT true NOT NULL,
  pack_id uuid,
  retired_at timestamptz,
  retired_by uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.permit_template ADD CONSTRAINT pk_permit_template PRIMARY KEY (org_id, id);
ALTER TABLE app.permit_template ADD CONSTRAINT ck_permit_template_retired CHECK (active = (retired_at IS NULL) AND (retired_at IS NULL) = (retired_by IS NULL));
ALTER TABLE app.permit_template ADD CONSTRAINT fk_permit_template_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.permit_template ADD CONSTRAINT fk_permit_template_pack_id FOREIGN KEY (pack_id) REFERENCES platform.pack (id);
ALTER TABLE app.permit_template ADD CONSTRAINT fk_permit_template_retired_by FOREIGN KEY (org_id, retired_by) REFERENCES app.app_user (org_id, id);
CREATE UNIQUE INDEX ux_permit_template_name ON app.permit_template (org_id, lower(btrim(name))) WHERE active;
CREATE INDEX ix_permit_template_pack_id ON app.permit_template (pack_id) WHERE pack_id IS NOT NULL;
CREATE INDEX ix_permit_template_retired_by ON app.permit_template (org_id, retired_by) WHERE retired_by IS NOT NULL;
ALTER TABLE app.permit_template ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.permit_template FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.permit_template AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.permit_template FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.permit_template TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.permit_template FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.permit_template FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.permit_template FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.permit_template FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('pack_id', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 3. checklist_template_step
CREATE TABLE app.checklist_template_step (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  version_id uuid NOT NULL,
  sequence integer CHECK (sequence >= 1) NOT NULL,
  step_type text CHECK (step_type IN ('check','number','text','photo','signature','pick_list')) NOT NULL,
  label text CHECK (char_length(btrim(label)) BETWEEN 1 AND 200) NOT NULL,
  help_text text CHECK (help_text IS NULL OR char_length(help_text) BETWEEN 1 AND 500),
  required boolean DEFAULT true NOT NULL,
  before_start boolean DEFAULT false NOT NULL,
  block_mode text CHECK (block_mode IS NULL OR block_mode IN ('hard','warn_reason')),
  repeat_per_asset boolean DEFAULT false NOT NULL,
  unit_id uuid,
  min_value numeric,
  max_value numeric,
  meter_id uuid,
  max_length integer CHECK (max_length IS NULL OR max_length BETWEEN 1 AND 4000),
  min_count integer CHECK (min_count IS NULL OR min_count BETWEEN 0 AND 20),
  allow_before_after boolean DEFAULT false NOT NULL,
  meaning_id uuid,
  signer_role_id uuid,
  choices jsonb DEFAULT '[]'::jsonb NOT NULL,
  on_fail text DEFAULT 'none' CHECK (on_fail IN ('none','follow_up','notify','follow_up_and_notify')) NOT NULL,
  notify_role_ids uuid[] DEFAULT '{}'::uuid[] NOT NULL,
  notify_user_ids uuid[] DEFAULT '{}'::uuid[] NOT NULL,
  follow_up_type_id uuid,
  offer_out_of_service boolean DEFAULT false NOT NULL,
  removed_at timestamptz,
  removed_by uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.checklist_template_step ADD CONSTRAINT pk_checklist_template_step PRIMARY KEY (org_id, id);
ALTER TABLE app.checklist_template_step ADD CONSTRAINT uq_checklist_template_step_version UNIQUE (org_id, version_id, id);
ALTER TABLE app.checklist_template_step ADD CONSTRAINT ck_checklist_template_step_block_mode CHECK (block_mode IS NULL OR before_start);
ALTER TABLE app.checklist_template_step ADD CONSTRAINT ck_checklist_template_step_number_fields CHECK (step_type = 'number' OR (unit_id IS NULL AND min_value IS NULL AND max_value IS NULL AND meter_id IS NULL));
ALTER TABLE app.checklist_template_step ADD CONSTRAINT ck_checklist_template_step_tolerance CHECK (min_value IS NULL OR max_value IS NULL OR min_value <= max_value);
ALTER TABLE app.checklist_template_step ADD CONSTRAINT ck_checklist_template_step_text_fields CHECK (step_type = 'text' OR max_length IS NULL);
ALTER TABLE app.checklist_template_step ADD CONSTRAINT ck_checklist_template_step_photo_fields CHECK (step_type = 'photo' OR (min_count IS NULL AND NOT allow_before_after));
ALTER TABLE app.checklist_template_step ADD CONSTRAINT ck_checklist_template_step_signature_fields CHECK (step_type = 'signature' OR (meaning_id IS NULL AND signer_role_id IS NULL));
ALTER TABLE app.checklist_template_step ADD CONSTRAINT ck_checklist_template_step_choices CHECK (jsonb_typeof(choices) = 'array' AND jsonb_array_length(choices) <= 50 AND (step_type = 'pick_list' OR jsonb_array_length(choices) = 0));
ALTER TABLE app.checklist_template_step ADD CONSTRAINT ck_checklist_template_step_notify CHECK (cardinality(notify_role_ids) <= 50 AND array_position(notify_role_ids, NULL) IS NULL AND cardinality(notify_user_ids) <= 50 AND array_position(notify_user_ids, NULL) IS NULL);
ALTER TABLE app.checklist_template_step ADD CONSTRAINT ck_checklist_template_step_removed CHECK ((removed_at IS NULL) = (removed_by IS NULL));
ALTER TABLE app.checklist_template_step ADD CONSTRAINT fk_checklist_template_step_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.checklist_template_step ADD CONSTRAINT fk_checklist_template_step_version_id FOREIGN KEY (org_id, version_id) REFERENCES app.checklist_template_version (org_id, id);
ALTER TABLE app.checklist_template_step ADD CONSTRAINT fk_checklist_template_step_unit_id FOREIGN KEY (org_id, unit_id) REFERENCES app.config_list_value (org_id, id);
ALTER TABLE app.checklist_template_step ADD CONSTRAINT fk_checklist_template_step_meter_id FOREIGN KEY (org_id, meter_id) REFERENCES app.meter (org_id, id);
ALTER TABLE app.checklist_template_step ADD CONSTRAINT fk_checklist_template_step_meaning_id FOREIGN KEY (org_id, meaning_id) REFERENCES app.config_list_value (org_id, id);
ALTER TABLE app.checklist_template_step ADD CONSTRAINT fk_checklist_template_step_signer_role_id FOREIGN KEY (org_id, signer_role_id) REFERENCES app.role (org_id, id);
ALTER TABLE app.checklist_template_step ADD CONSTRAINT fk_checklist_template_step_follow_up_type_id FOREIGN KEY (org_id, follow_up_type_id) REFERENCES app.config_list_value (org_id, id);
ALTER TABLE app.checklist_template_step ADD CONSTRAINT fk_checklist_template_step_removed_by FOREIGN KEY (org_id, removed_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_checklist_template_step_version_id ON app.checklist_template_step (org_id, version_id, sequence);
CREATE INDEX ix_checklist_template_step_unit_id ON app.checklist_template_step (org_id, unit_id) WHERE unit_id IS NOT NULL;
CREATE INDEX ix_checklist_template_step_meter_id ON app.checklist_template_step (org_id, meter_id) WHERE meter_id IS NOT NULL;
CREATE INDEX ix_checklist_template_step_meaning_id ON app.checklist_template_step (org_id, meaning_id) WHERE meaning_id IS NOT NULL;
CREATE INDEX ix_checklist_template_step_signer_role_id ON app.checklist_template_step (org_id, signer_role_id) WHERE signer_role_id IS NOT NULL;
CREATE INDEX ix_checklist_template_step_follow_up_type_id ON app.checklist_template_step (org_id, follow_up_type_id) WHERE follow_up_type_id IS NOT NULL;
CREATE INDEX ix_checklist_template_step_removed_by ON app.checklist_template_step (org_id, removed_by) WHERE removed_by IS NOT NULL;
ALTER TABLE app.checklist_template_step ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.checklist_template_step FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.checklist_template_step AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.checklist_template_step FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.checklist_template_step TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.checklist_template_step FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.checklist_template_step FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.checklist_template_step FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.checklist_template_step FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('version_id', 'created_at', 'created_by');
CREATE TRIGGER tg_checklist_version_child_frozen BEFORE INSERT OR UPDATE ON app.checklist_template_step
  FOR EACH ROW EXECUTE FUNCTION app.tg_checklist_version_child_frozen();

-- ---------------------------------------------------------------- 4. checklist_template_safety_item
CREATE TABLE app.checklist_template_safety_item (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  version_id uuid NOT NULL,
  sequence integer CHECK (sequence >= 1) NOT NULL,
  kind text CHECK (kind IN ('hazard','ppe','permit','loto')) NOT NULL,
  text text CHECK (text IS NULL OR char_length(btrim(text)) BETWEEN 1 AND 500),
  ppe_value_id uuid,
  permit_template_id uuid,
  document_revision_id uuid,
  required boolean DEFAULT true NOT NULL,
  removed_at timestamptz,
  removed_by uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.checklist_template_safety_item ADD CONSTRAINT pk_checklist_template_safety_item PRIMARY KEY (org_id, id);
ALTER TABLE app.checklist_template_safety_item ADD CONSTRAINT uq_checklist_template_safety_item_version UNIQUE (org_id, version_id, id);
ALTER TABLE app.checklist_template_safety_item ADD CONSTRAINT ck_checklist_template_safety_item_hazard CHECK (kind <> 'hazard' OR text IS NOT NULL);
ALTER TABLE app.checklist_template_safety_item ADD CONSTRAINT ck_checklist_template_safety_item_kind_fields CHECK ((ppe_value_id IS NULL OR kind = 'ppe') AND (permit_template_id IS NULL OR kind = 'permit') AND (document_revision_id IS NULL OR kind = 'loto'));
ALTER TABLE app.checklist_template_safety_item ADD CONSTRAINT ck_checklist_template_safety_item_removed CHECK ((removed_at IS NULL) = (removed_by IS NULL));
ALTER TABLE app.checklist_template_safety_item ADD CONSTRAINT fk_checklist_template_safety_item_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.checklist_template_safety_item ADD CONSTRAINT fk_checklist_template_safety_item_version_id FOREIGN KEY (org_id, version_id) REFERENCES app.checklist_template_version (org_id, id);
ALTER TABLE app.checklist_template_safety_item ADD CONSTRAINT fk_checklist_template_safety_item_ppe_value_id FOREIGN KEY (org_id, ppe_value_id) REFERENCES app.config_list_value (org_id, id);
ALTER TABLE app.checklist_template_safety_item ADD CONSTRAINT fk_checklist_template_safety_item_permit_template_id FOREIGN KEY (org_id, permit_template_id) REFERENCES app.permit_template (org_id, id);
ALTER TABLE app.checklist_template_safety_item ADD CONSTRAINT fk_checklist_template_safety_item_document_revision_id FOREIGN KEY (org_id, document_revision_id) REFERENCES app.document_revision (org_id, id);
ALTER TABLE app.checklist_template_safety_item ADD CONSTRAINT fk_checklist_template_safety_item_removed_by FOREIGN KEY (org_id, removed_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_checklist_template_safety_item_version_id ON app.checklist_template_safety_item (org_id, version_id, sequence);
CREATE INDEX ix_checklist_template_safety_item_ppe_value_id ON app.checklist_template_safety_item (org_id, ppe_value_id) WHERE ppe_value_id IS NOT NULL;
CREATE INDEX ix_checklist_template_safety_item_permit_template_id ON app.checklist_template_safety_item (org_id, permit_template_id) WHERE permit_template_id IS NOT NULL;
CREATE INDEX ix_checklist_template_safety_item_document_revision_id ON app.checklist_template_safety_item (org_id, document_revision_id) WHERE document_revision_id IS NOT NULL;
CREATE INDEX ix_checklist_template_safety_item_removed_by ON app.checklist_template_safety_item (org_id, removed_by) WHERE removed_by IS NOT NULL;
ALTER TABLE app.checklist_template_safety_item ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.checklist_template_safety_item FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.checklist_template_safety_item AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.checklist_template_safety_item FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.checklist_template_safety_item TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.checklist_template_safety_item FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.checklist_template_safety_item FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.checklist_template_safety_item FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.checklist_template_safety_item FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('version_id', 'created_at', 'created_by');
CREATE TRIGGER tg_checklist_version_child_frozen BEFORE INSERT OR UPDATE ON app.checklist_template_safety_item
  FOR EACH ROW EXECUTE FUNCTION app.tg_checklist_version_child_frozen();

-- ---------------------------------------------------------------- 5. checklist_template_attachment
CREATE TABLE app.checklist_template_attachment (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  template_id uuid NOT NULL,
  target_kind text CHECK (target_kind IN ('work_order_type','asset_class','asset')) NOT NULL,
  type_value_id uuid,
  asset_class_id uuid,
  asset_id uuid,
  auto_attach boolean DEFAULT false NOT NULL,
  active boolean DEFAULT true NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.checklist_template_attachment ADD CONSTRAINT pk_checklist_template_attachment PRIMARY KEY (org_id, id);
ALTER TABLE app.checklist_template_attachment ADD CONSTRAINT ck_checklist_template_attachment_target CHECK (num_nonnulls(type_value_id, asset_class_id, asset_id) = 1
  AND (target_kind <> 'work_order_type' OR type_value_id IS NOT NULL) AND (target_kind <> 'asset_class' OR asset_class_id IS NOT NULL) AND (target_kind <> 'asset' OR asset_id IS NOT NULL));
ALTER TABLE app.checklist_template_attachment ADD CONSTRAINT fk_checklist_template_attachment_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.checklist_template_attachment ADD CONSTRAINT fk_checklist_template_attachment_template_id FOREIGN KEY (org_id, template_id) REFERENCES app.checklist_template (org_id, id);
ALTER TABLE app.checklist_template_attachment ADD CONSTRAINT fk_checklist_template_attachment_type_value_id FOREIGN KEY (org_id, type_value_id) REFERENCES app.config_list_value (org_id, id);
ALTER TABLE app.checklist_template_attachment ADD CONSTRAINT fk_checklist_template_attachment_asset_class_id FOREIGN KEY (org_id, asset_class_id) REFERENCES app.asset_class (org_id, id);
ALTER TABLE app.checklist_template_attachment ADD CONSTRAINT fk_checklist_template_attachment_asset_id FOREIGN KEY (org_id, asset_id) REFERENCES app.asset (org_id, id);
-- one active rule per template and target
CREATE UNIQUE INDEX ux_checklist_template_attachment_target ON app.checklist_template_attachment (org_id, template_id, target_kind, COALESCE(type_value_id, asset_class_id, asset_id)) WHERE active;
CREATE INDEX ix_checklist_template_attachment_type_value_id ON app.checklist_template_attachment (org_id, type_value_id) WHERE type_value_id IS NOT NULL;
CREATE INDEX ix_checklist_template_attachment_asset_class_id ON app.checklist_template_attachment (org_id, asset_class_id) WHERE asset_class_id IS NOT NULL;
CREATE INDEX ix_checklist_template_attachment_asset_id ON app.checklist_template_attachment (org_id, asset_id) WHERE asset_id IS NOT NULL;
ALTER TABLE app.checklist_template_attachment ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.checklist_template_attachment FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.checklist_template_attachment AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.checklist_template_attachment FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.checklist_template_attachment TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.checklist_template_attachment FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.checklist_template_attachment FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.checklist_template_attachment FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.checklist_template_attachment FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('template_id', 'target_kind', 'type_value_id', 'asset_class_id', 'asset_id', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 6. work_order_template
CREATE TABLE app.work_order_template (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  name text CHECK (char_length(btrim(name)) BETWEEN 1 AND 200) NOT NULL,
  title text CHECK (char_length(title) BETWEEN 3 AND 200) NOT NULL,
  description text CHECK (description IS NULL OR char_length(description) BETWEEN 1 AND 4000),
  type_id uuid,
  priority_id uuid,
  asset_class_id uuid,
  estimated_hours numeric(9,2) CHECK (estimated_hours IS NULL OR estimated_hours >= 0),
  checklist_template_id uuid,
  required_qualification_type_ids uuid[] DEFAULT '{}'::uuid[] NOT NULL,
  planned_work boolean DEFAULT false NOT NULL,
  status text DEFAULT 'active' CHECK (status IN ('active','retired')) NOT NULL,
  retired_at timestamptz,
  retired_by uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.work_order_template ADD CONSTRAINT pk_work_order_template PRIMARY KEY (org_id, id);
ALTER TABLE app.work_order_template ADD CONSTRAINT ck_work_order_template_qualifications CHECK (cardinality(required_qualification_type_ids) <= 50 AND array_position(required_qualification_type_ids, NULL) IS NULL);
ALTER TABLE app.work_order_template ADD CONSTRAINT ck_work_order_template_retired CHECK ((status = 'retired') = (retired_at IS NOT NULL) AND (retired_at IS NULL) = (retired_by IS NULL));
ALTER TABLE app.work_order_template ADD CONSTRAINT fk_work_order_template_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.work_order_template ADD CONSTRAINT fk_work_order_template_type_id FOREIGN KEY (org_id, type_id) REFERENCES app.config_list_value (org_id, id);
ALTER TABLE app.work_order_template ADD CONSTRAINT fk_work_order_template_priority_id FOREIGN KEY (org_id, priority_id) REFERENCES app.config_list_value (org_id, id);
ALTER TABLE app.work_order_template ADD CONSTRAINT fk_work_order_template_asset_class_id FOREIGN KEY (org_id, asset_class_id) REFERENCES app.asset_class (org_id, id);
ALTER TABLE app.work_order_template ADD CONSTRAINT fk_work_order_template_checklist_template_id FOREIGN KEY (org_id, checklist_template_id) REFERENCES app.checklist_template (org_id, id);
ALTER TABLE app.work_order_template ADD CONSTRAINT fk_work_order_template_retired_by FOREIGN KEY (org_id, retired_by) REFERENCES app.app_user (org_id, id);
CREATE UNIQUE INDEX ux_work_order_template_name ON app.work_order_template (org_id, lower(btrim(name))) WHERE status = 'active';
CREATE INDEX ix_work_order_template_type_id ON app.work_order_template (org_id, type_id) WHERE type_id IS NOT NULL;
CREATE INDEX ix_work_order_template_priority_id ON app.work_order_template (org_id, priority_id) WHERE priority_id IS NOT NULL;
CREATE INDEX ix_work_order_template_asset_class_id ON app.work_order_template (org_id, asset_class_id) WHERE asset_class_id IS NOT NULL;
CREATE INDEX ix_work_order_template_checklist_template_id ON app.work_order_template (org_id, checklist_template_id) WHERE checklist_template_id IS NOT NULL;
CREATE INDEX ix_work_order_template_retired_by ON app.work_order_template (org_id, retired_by) WHERE retired_by IS NOT NULL;
ALTER TABLE app.work_order_template ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.work_order_template FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.work_order_template AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.work_order_template FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.work_order_template TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.work_order_template FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.work_order_template FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.work_order_template FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_order_template FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('created_at', 'created_by');

-- ---------------------------------------------------------------- existing tables: asset line key, work order source template and parent keys
-- children name an asset line of their own order through (org_id, work_order_id, id)
ALTER TABLE app.work_order_asset ADD CONSTRAINT uq_work_order_asset_order_line UNIQUE (org_id, work_order_id, id);

-- F60: the work order template an order was started from (source 'template'); immutable like source (M034)
ALTER TABLE app.work_order ADD COLUMN work_order_template_id uuid;
ALTER TABLE app.work_order ADD CONSTRAINT fk_work_order_work_order_template_id FOREIGN KEY (org_id, work_order_template_id) REFERENCES app.work_order_template (org_id, id);
CREATE INDEX ix_work_order_work_order_template_id ON app.work_order (org_id, work_order_template_id) WHERE work_order_template_id IS NOT NULL;
DROP TRIGGER tg_immutable_keys ON app.work_order;
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_order FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('number', 'qr_code', 'source', 'work_order_template_id', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 8. work_order_step
CREATE TABLE app.work_order_step (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  work_order_id uuid NOT NULL,
  work_order_asset_id uuid,
  sequence integer CHECK (sequence >= 1) NOT NULL,
  source_template_id uuid NOT NULL,
  source_version_id uuid NOT NULL,
  source_step_id uuid NOT NULL,
  step_type text CHECK (step_type IN ('check','number','text','photo','signature','pick_list')) NOT NULL,
  label text CHECK (char_length(btrim(label)) BETWEEN 1 AND 200) NOT NULL,
  help_text text CHECK (help_text IS NULL OR char_length(help_text) BETWEEN 1 AND 500),
  required boolean DEFAULT true NOT NULL,
  before_start boolean DEFAULT false NOT NULL,
  block_mode text CHECK (block_mode IS NULL OR block_mode IN ('hard','warn_reason')),
  unit_id uuid,
  min_value numeric,
  max_value numeric,
  meter_id uuid,
  max_length integer CHECK (max_length IS NULL OR max_length BETWEEN 1 AND 4000),
  min_count integer CHECK (min_count IS NULL OR min_count BETWEEN 0 AND 20),
  allow_before_after boolean DEFAULT false NOT NULL,
  meaning_id uuid,
  signer_role_id uuid,
  choices jsonb DEFAULT '[]'::jsonb NOT NULL,
  on_fail text DEFAULT 'none' CHECK (on_fail IN ('none','follow_up','notify','follow_up_and_notify')) NOT NULL,
  notify_role_ids uuid[] DEFAULT '{}'::uuid[] NOT NULL,
  notify_user_ids uuid[] DEFAULT '{}'::uuid[] NOT NULL,
  follow_up_type_id uuid,
  offer_out_of_service boolean DEFAULT false NOT NULL,
  result text DEFAULT 'pending' CHECK (result IN ('pending','passed','failed','done','skipped','not_applicable','nothing_found')) NOT NULL,
  value_text text CHECK (value_text IS NULL OR char_length(value_text) BETWEEN 1 AND 4000),
  value_number numeric,
  unit text CHECK (unit IS NULL OR char_length(unit) BETWEEN 1 AND 60),
  out_of_tolerance boolean DEFAULT false NOT NULL,
  choice_value text CHECK (choice_value IS NULL OR char_length(choice_value) BETWEEN 1 AND 100),
  note text CHECK (note IS NULL OR char_length(note) BETWEEN 1 AND 2000),
  signature_id uuid,
  skip_reason text CHECK (skip_reason IS NULL OR char_length(skip_reason) BETWEEN 1 AND 500),
  completed_by uuid,
  occurred_at timestamptz,
  recorded_at timestamptz,
  late_entry boolean DEFAULT false NOT NULL,
  late_reason text CHECK (late_reason IS NULL OR char_length(late_reason) BETWEEN 1 AND 500),
  follow_up_work_order_id uuid,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.work_order_step ADD CONSTRAINT pk_work_order_step PRIMARY KEY (org_id, id);
ALTER TABLE app.work_order_step ADD CONSTRAINT uq_work_order_step_order UNIQUE (org_id, work_order_id, id);
-- copy at creation is idempotent: one copy per order, asset line (none for an order-level step) and source step
ALTER TABLE app.work_order_step ADD CONSTRAINT uq_work_order_step_copy UNIQUE NULLS NOT DISTINCT (org_id, work_order_id, work_order_asset_id, source_step_id);
ALTER TABLE app.work_order_step ADD CONSTRAINT ck_work_order_step_block_mode CHECK (block_mode IS NULL OR before_start);
ALTER TABLE app.work_order_step ADD CONSTRAINT ck_work_order_step_tolerance CHECK (min_value IS NULL OR max_value IS NULL OR min_value <= max_value);
ALTER TABLE app.work_order_step ADD CONSTRAINT ck_work_order_step_choices CHECK (jsonb_typeof(choices) = 'array' AND jsonb_array_length(choices) <= 50 AND (step_type = 'pick_list' OR jsonb_array_length(choices) = 0));
ALTER TABLE app.work_order_step ADD CONSTRAINT ck_work_order_step_notify CHECK (cardinality(notify_role_ids) <= 50 AND array_position(notify_role_ids, NULL) IS NULL AND cardinality(notify_user_ids) <= 50 AND array_position(notify_user_ids, NULL) IS NULL);
-- ST1-ST4: passed and nothing_found only on check steps, done never on a check step
ALTER TABLE app.work_order_step ADD CONSTRAINT ck_work_order_step_result_type CHECK ((result NOT IN ('passed','nothing_found') OR step_type = 'check') AND (result <> 'done' OR step_type <> 'check'));
ALTER TABLE app.work_order_step ADD CONSTRAINT ck_work_order_step_recorded CHECK ((result = 'pending') = (recorded_at IS NULL) AND (recorded_at IS NULL) = (completed_by IS NULL) AND (recorded_at IS NULL) = (occurred_at IS NULL));
ALTER TABLE app.work_order_step ADD CONSTRAINT ck_work_order_step_skip_reason CHECK (result <> 'skipped' OR skip_reason IS NOT NULL);
ALTER TABLE app.work_order_step ADD CONSTRAINT ck_work_order_step_number_value CHECK ((value_number IS NULL AND NOT out_of_tolerance OR step_type = 'number') AND (result <> 'done' OR step_type <> 'number' OR (value_number IS NOT NULL AND unit IS NOT NULL)));
ALTER TABLE app.work_order_step ADD CONSTRAINT ck_work_order_step_choice_value CHECK (choice_value IS NULL OR step_type = 'pick_list');
ALTER TABLE app.work_order_step ADD CONSTRAINT ck_work_order_step_late CHECK (late_reason IS NULL OR late_entry);
ALTER TABLE app.work_order_step ADD CONSTRAINT fk_work_order_step_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.work_order_step ADD CONSTRAINT fk_work_order_step_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.work_order_step ADD CONSTRAINT fk_work_order_step_work_order_asset_id FOREIGN KEY (org_id, work_order_id, work_order_asset_id) REFERENCES app.work_order_asset (org_id, work_order_id, id);
ALTER TABLE app.work_order_step ADD CONSTRAINT fk_work_order_step_source_version_id FOREIGN KEY (org_id, source_template_id, source_version_id) REFERENCES app.checklist_template_version (org_id, template_id, id);
ALTER TABLE app.work_order_step ADD CONSTRAINT fk_work_order_step_source_step_id FOREIGN KEY (org_id, source_version_id, source_step_id) REFERENCES app.checklist_template_step (org_id, version_id, id);
ALTER TABLE app.work_order_step ADD CONSTRAINT fk_work_order_step_unit_id FOREIGN KEY (org_id, unit_id) REFERENCES app.config_list_value (org_id, id);
ALTER TABLE app.work_order_step ADD CONSTRAINT fk_work_order_step_meter_id FOREIGN KEY (org_id, meter_id) REFERENCES app.meter (org_id, id);
ALTER TABLE app.work_order_step ADD CONSTRAINT fk_work_order_step_meaning_id FOREIGN KEY (org_id, meaning_id) REFERENCES app.config_list_value (org_id, id);
ALTER TABLE app.work_order_step ADD CONSTRAINT fk_work_order_step_signer_role_id FOREIGN KEY (org_id, signer_role_id) REFERENCES app.role (org_id, id);
ALTER TABLE app.work_order_step ADD CONSTRAINT fk_work_order_step_follow_up_type_id FOREIGN KEY (org_id, follow_up_type_id) REFERENCES app.config_list_value (org_id, id);
ALTER TABLE app.work_order_step ADD CONSTRAINT fk_work_order_step_completed_by FOREIGN KEY (org_id, completed_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.work_order_step ADD CONSTRAINT fk_work_order_step_follow_up_work_order_id FOREIGN KEY (org_id, follow_up_work_order_id) REFERENCES app.work_order (org_id, id);
CREATE INDEX ix_work_order_step_work_order_id ON app.work_order_step (org_id, work_order_id, work_order_asset_id, sequence);
CREATE INDEX ix_work_order_step_work_order_asset_id ON app.work_order_step (org_id, work_order_asset_id) WHERE work_order_asset_id IS NOT NULL;
CREATE INDEX ix_work_order_step_source_version_id ON app.work_order_step (org_id, source_template_id, source_version_id);
CREATE INDEX ix_work_order_step_source_step_id ON app.work_order_step (org_id, source_version_id, source_step_id);
CREATE INDEX ix_work_order_step_unit_id ON app.work_order_step (org_id, unit_id) WHERE unit_id IS NOT NULL;
CREATE INDEX ix_work_order_step_meter_id ON app.work_order_step (org_id, meter_id) WHERE meter_id IS NOT NULL;
CREATE INDEX ix_work_order_step_meaning_id ON app.work_order_step (org_id, meaning_id) WHERE meaning_id IS NOT NULL;
CREATE INDEX ix_work_order_step_signer_role_id ON app.work_order_step (org_id, signer_role_id) WHERE signer_role_id IS NOT NULL;
CREATE INDEX ix_work_order_step_follow_up_type_id ON app.work_order_step (org_id, follow_up_type_id) WHERE follow_up_type_id IS NOT NULL;
CREATE INDEX ix_work_order_step_completed_by ON app.work_order_step (org_id, completed_by) WHERE completed_by IS NOT NULL;
CREATE INDEX ix_work_order_step_follow_up_work_order_id ON app.work_order_step (org_id, follow_up_work_order_id) WHERE follow_up_work_order_id IS NOT NULL;
CREATE INDEX ix_work_order_step_failed ON app.work_order_step (org_id, work_order_id) WHERE result = 'failed';
ALTER TABLE app.work_order_step ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.work_order_step FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.work_order_step AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.work_order_step FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.work_order_step TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.work_order_step FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.work_order_step FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.work_order_step FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
-- the snapshot of the definition never changes (a later template edit never changes an open order)
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_order_step FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'work_order_id', 'work_order_asset_id', 'sequence', 'source_template_id', 'source_version_id', 'source_step_id', 'step_type', 'label',
  'help_text', 'required', 'before_start', 'block_mode', 'unit_id', 'min_value', 'max_value', 'meter_id', 'max_length', 'min_count',
  'allow_before_after', 'meaning_id', 'signer_role_id', 'choices', 'on_fail', 'notify_role_ids', 'notify_user_ids', 'follow_up_type_id',
  'offer_out_of_service', 'created_at', 'created_by');
CREATE TRIGGER tg_work_order_child_sealed BEFORE INSERT OR UPDATE ON app.work_order_step
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_child_sealed();

-- spec 5.1: a recorded result never returns to pending; the follow-up link is set once (ST6)
CREATE FUNCTION app.tg_work_order_step_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.result <> 'pending' AND NEW.result = 'pending' THEN
    RAISE EXCEPTION 'work order step % has a result and cannot return to pending (revise it)', OLD.id USING ERRCODE = 'WW001';
  END IF;
  IF OLD.follow_up_work_order_id IS NOT NULL AND NEW.follow_up_work_order_id IS DISTINCT FROM OLD.follow_up_work_order_id THEN
    RAISE EXCEPTION 'the follow-up work order of step % is set and cannot change', OLD.id USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_work_order_step_guard BEFORE UPDATE ON app.work_order_step
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_step_guard();

-- the parent keys the M030 comment deferred: a follow-up names an existing parent order, and its first parent step is a
-- step of that order; a step photo is a step of the same order
ALTER TABLE app.work_order ADD CONSTRAINT fk_work_order_parent_work_order_id FOREIGN KEY (org_id, parent_work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.work_order ADD CONSTRAINT fk_work_order_parent_step_id FOREIGN KEY (org_id, parent_work_order_id, parent_step_id) REFERENCES app.work_order_step (org_id, work_order_id, id);
CREATE INDEX ix_work_order_parent_step_id ON app.work_order (org_id, parent_work_order_id, parent_step_id) WHERE parent_step_id IS NOT NULL;
ALTER TABLE app.work_order_attachment ADD CONSTRAINT fk_work_order_attachment_step_id FOREIGN KEY (org_id, work_order_id, step_id) REFERENCES app.work_order_step (org_id, work_order_id, id);
CREATE INDEX ix_work_order_attachment_step_id ON app.work_order_attachment (org_id, work_order_id, step_id) WHERE step_id IS NOT NULL;

-- ---------------------------------------------------------------- 9. work_order_safety_item
CREATE TABLE app.work_order_safety_item (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  work_order_id uuid NOT NULL,
  sequence integer CHECK (sequence >= 1) NOT NULL,
  origin text DEFAULT 'template' CHECK (origin IN ('template','asset_class','planner')) NOT NULL,
  source_template_id uuid,
  source_version_id uuid,
  source_item_id uuid,
  kind text CHECK (kind IN ('hazard','ppe','permit','loto')) NOT NULL,
  text text CHECK (text IS NULL OR char_length(btrim(text)) BETWEEN 1 AND 500),
  ppe_value_id uuid,
  permit_template_id uuid,
  legally_required boolean,
  document_revision_id uuid,
  required boolean DEFAULT true NOT NULL,
  removed_at timestamptz,
  removed_by uuid,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.work_order_safety_item ADD CONSTRAINT pk_work_order_safety_item PRIMARY KEY (org_id, id);
ALTER TABLE app.work_order_safety_item ADD CONSTRAINT ck_work_order_safety_item_source CHECK ((origin = 'template') = (source_item_id IS NOT NULL) AND (source_item_id IS NULL) = (source_version_id IS NULL) AND (source_version_id IS NULL) = (source_template_id IS NULL));
ALTER TABLE app.work_order_safety_item ADD CONSTRAINT ck_work_order_safety_item_hazard CHECK (kind <> 'hazard' OR text IS NOT NULL);
ALTER TABLE app.work_order_safety_item ADD CONSTRAINT ck_work_order_safety_item_kind_fields CHECK ((ppe_value_id IS NULL OR kind = 'ppe') AND (permit_template_id IS NULL OR kind = 'permit') AND (legally_required IS NULL OR kind = 'permit') AND (document_revision_id IS NULL OR kind = 'loto'));
ALTER TABLE app.work_order_safety_item ADD CONSTRAINT ck_work_order_safety_item_removed CHECK ((removed_at IS NULL) = (removed_by IS NULL));
ALTER TABLE app.work_order_safety_item ADD CONSTRAINT fk_work_order_safety_item_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.work_order_safety_item ADD CONSTRAINT fk_work_order_safety_item_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.work_order_safety_item ADD CONSTRAINT fk_work_order_safety_item_source_version_id FOREIGN KEY (org_id, source_template_id, source_version_id) REFERENCES app.checklist_template_version (org_id, template_id, id);
ALTER TABLE app.work_order_safety_item ADD CONSTRAINT fk_work_order_safety_item_source_item_id FOREIGN KEY (org_id, source_version_id, source_item_id) REFERENCES app.checklist_template_safety_item (org_id, version_id, id);
ALTER TABLE app.work_order_safety_item ADD CONSTRAINT fk_work_order_safety_item_ppe_value_id FOREIGN KEY (org_id, ppe_value_id) REFERENCES app.config_list_value (org_id, id);
ALTER TABLE app.work_order_safety_item ADD CONSTRAINT fk_work_order_safety_item_permit_template_id FOREIGN KEY (org_id, permit_template_id) REFERENCES app.permit_template (org_id, id);
ALTER TABLE app.work_order_safety_item ADD CONSTRAINT fk_work_order_safety_item_document_revision_id FOREIGN KEY (org_id, document_revision_id) REFERENCES app.document_revision (org_id, id);
ALTER TABLE app.work_order_safety_item ADD CONSTRAINT fk_work_order_safety_item_removed_by FOREIGN KEY (org_id, removed_by) REFERENCES app.app_user (org_id, id);
-- copy at creation is idempotent: one copy of a template safety item per order
CREATE UNIQUE INDEX ux_work_order_safety_item_copy ON app.work_order_safety_item (org_id, work_order_id, source_item_id) WHERE source_item_id IS NOT NULL;
CREATE INDEX ix_work_order_safety_item_work_order_id ON app.work_order_safety_item (org_id, work_order_id, sequence);
CREATE INDEX ix_work_order_safety_item_source_version_id ON app.work_order_safety_item (org_id, source_template_id, source_version_id) WHERE source_version_id IS NOT NULL;
CREATE INDEX ix_work_order_safety_item_source_item_id ON app.work_order_safety_item (org_id, source_version_id, source_item_id) WHERE source_item_id IS NOT NULL;
CREATE INDEX ix_work_order_safety_item_ppe_value_id ON app.work_order_safety_item (org_id, ppe_value_id) WHERE ppe_value_id IS NOT NULL;
CREATE INDEX ix_work_order_safety_item_permit_template_id ON app.work_order_safety_item (org_id, permit_template_id) WHERE permit_template_id IS NOT NULL;
CREATE INDEX ix_work_order_safety_item_document_revision_id ON app.work_order_safety_item (org_id, document_revision_id) WHERE document_revision_id IS NOT NULL;
CREATE INDEX ix_work_order_safety_item_removed_by ON app.work_order_safety_item (org_id, removed_by) WHERE removed_by IS NOT NULL;
ALTER TABLE app.work_order_safety_item ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.work_order_safety_item FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.work_order_safety_item AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.work_order_safety_item FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.work_order_safety_item TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.work_order_safety_item FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.work_order_safety_item FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.work_order_safety_item FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_order_safety_item FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('work_order_id', 'origin', 'source_template_id', 'source_version_id', 'source_item_id', 'kind', 'legally_required', 'created_at', 'created_by');
CREATE TRIGGER tg_work_order_child_sealed BEFORE INSERT OR UPDATE ON app.work_order_safety_item
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_child_sealed();

-- ---------------------------------------------------------------- 10. work_order_origin_step (insert-only)
CREATE TABLE app.work_order_origin_step (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  work_order_id uuid NOT NULL,
  parent_work_order_id uuid NOT NULL,
  parent_step_id uuid NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.work_order_origin_step ADD CONSTRAINT pk_work_order_origin_step PRIMARY KEY (org_id, id);
-- ST6 idempotent: one follow-up per failed parent step
ALTER TABLE app.work_order_origin_step ADD CONSTRAINT uq_work_order_origin_step_parent_step UNIQUE (org_id, parent_step_id);
ALTER TABLE app.work_order_origin_step ADD CONSTRAINT ck_work_order_origin_step_not_self CHECK (work_order_id <> parent_work_order_id);
ALTER TABLE app.work_order_origin_step ADD CONSTRAINT fk_work_order_origin_step_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.work_order_origin_step ADD CONSTRAINT fk_work_order_origin_step_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.work_order_origin_step ADD CONSTRAINT fk_work_order_origin_step_parent_work_order_id FOREIGN KEY (org_id, parent_work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.work_order_origin_step ADD CONSTRAINT fk_work_order_origin_step_parent_step_id FOREIGN KEY (org_id, parent_work_order_id, parent_step_id) REFERENCES app.work_order_step (org_id, work_order_id, id);
CREATE INDEX ix_work_order_origin_step_work_order_id ON app.work_order_origin_step (org_id, work_order_id);
CREATE INDEX ix_work_order_origin_step_parent_work_order_id ON app.work_order_origin_step (org_id, parent_work_order_id, parent_step_id);
ALTER TABLE app.work_order_origin_step ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.work_order_origin_step FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.work_order_origin_step AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.work_order_origin_step FROM PUBLIC;
GRANT SELECT, INSERT ON app.work_order_origin_step TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.work_order_origin_step FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.work_order_origin_step FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.work_order_origin_step FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_order_origin_step FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('work_order_id');
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.work_order_origin_step FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();
CREATE TRIGGER tg_work_order_child_sealed BEFORE INSERT OR UPDATE ON app.work_order_origin_step
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_child_sealed();

-- ---------------------------------------------------------------- 11. inspection_record (regulated)
CREATE TABLE app.inspection_record (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  work_order_id uuid NOT NULL,
  work_order_asset_id uuid,
  checklist_template_id uuid NOT NULL,
  checklist_version_id uuid NOT NULL,
  asset_id uuid,
  occurred_at timestamptz NOT NULL,
  recorded_at timestamptz DEFAULT now() NOT NULL,
  late_entry boolean DEFAULT false NOT NULL,
  late_reason text CHECK (late_reason IS NULL OR char_length(late_reason) BETWEEN 1 AND 500),
  inspector_user_id uuid NOT NULL,
  inspector_name text CHECK (char_length(btrim(inspector_name)) BETWEEN 1 AND 200) NOT NULL,
  inspector_signature_id uuid,
  equipment_identifier text CHECK (equipment_identifier IS NULL OR char_length(equipment_identifier) BETWEEN 1 AND 100),
  description text CHECK (description IS NULL OR char_length(description) BETWEEN 1 AND 2000),
  result text CHECK (result IN ('pass','fail','flagged')) NOT NULL,
  state text DEFAULT 'recorded' CHECK (state IN ('recorded','superseded')) NOT NULL,
  supersedes_id uuid,
  superseded_by uuid,
  superseded_at timestamptz,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.inspection_record ADD CONSTRAINT pk_inspection_record PRIMARY KEY (org_id, id);
ALTER TABLE app.inspection_record ADD CONSTRAINT ck_inspection_record_asset CHECK ((work_order_asset_id IS NULL) = (asset_id IS NULL));
ALTER TABLE app.inspection_record ADD CONSTRAINT ck_inspection_record_superseded CHECK ((state = 'superseded') = (superseded_by IS NOT NULL) AND (superseded_by IS NULL) = (superseded_at IS NULL) AND superseded_by IS DISTINCT FROM id AND supersedes_id IS DISTINCT FROM id);
ALTER TABLE app.inspection_record ADD CONSTRAINT ck_inspection_record_late CHECK (late_reason IS NULL OR late_entry);
ALTER TABLE app.inspection_record ADD CONSTRAINT fk_inspection_record_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.inspection_record ADD CONSTRAINT fk_inspection_record_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.inspection_record ADD CONSTRAINT fk_inspection_record_work_order_asset_id FOREIGN KEY (org_id, work_order_id, work_order_asset_id) REFERENCES app.work_order_asset (org_id, work_order_id, id);
ALTER TABLE app.inspection_record ADD CONSTRAINT fk_inspection_record_asset_line FOREIGN KEY (org_id, work_order_id, asset_id) REFERENCES app.work_order_asset (org_id, work_order_id, asset_id);
ALTER TABLE app.inspection_record ADD CONSTRAINT fk_inspection_record_asset_id FOREIGN KEY (org_id, asset_id) REFERENCES app.asset (org_id, id);
ALTER TABLE app.inspection_record ADD CONSTRAINT fk_inspection_record_checklist_version_id FOREIGN KEY (org_id, checklist_template_id, checklist_version_id) REFERENCES app.checklist_template_version (org_id, template_id, id);
ALTER TABLE app.inspection_record ADD CONSTRAINT fk_inspection_record_inspector_user_id FOREIGN KEY (org_id, inspector_user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.inspection_record ADD CONSTRAINT fk_inspection_record_supersedes_id FOREIGN KEY (org_id, supersedes_id) REFERENCES app.inspection_record (org_id, id);
-- IN2: the old record names the new one before the new one is inserted (checked at commit)
ALTER TABLE app.inspection_record ADD CONSTRAINT fk_inspection_record_superseded_by FOREIGN KEY (org_id, superseded_by) REFERENCES app.inspection_record (org_id, id) DEFERRABLE INITIALLY DEFERRED;
-- one recorded record per asset line (none for an order without asset lines) and checklist run
CREATE UNIQUE INDEX ux_inspection_record_recorded ON app.inspection_record (org_id, work_order_id, work_order_asset_id, checklist_version_id) NULLS NOT DISTINCT WHERE state = 'recorded';
CREATE UNIQUE INDEX ux_inspection_record_supersedes_id ON app.inspection_record (org_id, supersedes_id) WHERE supersedes_id IS NOT NULL;
CREATE INDEX ix_inspection_record_work_order_id ON app.inspection_record (org_id, work_order_id, work_order_asset_id);
CREATE INDEX ix_inspection_record_asset_id ON app.inspection_record (org_id, asset_id, occurred_at DESC) WHERE asset_id IS NOT NULL;
CREATE INDEX ix_inspection_record_checklist_version_id ON app.inspection_record (org_id, checklist_template_id, checklist_version_id);
CREATE INDEX ix_inspection_record_inspector_user_id ON app.inspection_record (org_id, inspector_user_id);
CREATE INDEX ix_inspection_record_superseded_by ON app.inspection_record (org_id, superseded_by) WHERE superseded_by IS NOT NULL;
ALTER TABLE app.inspection_record ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.inspection_record FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.inspection_record AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.inspection_record FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.inspection_record TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.inspection_record FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.inspection_record FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.inspection_record FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.inspection_record FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('work_order_id', 'created_at', 'created_by');
CREATE TRIGGER tg_work_order_child_sealed BEFORE INSERT OR UPDATE ON app.inspection_record
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_child_sealed();

-- spec 2.1 and 9.1: a recorded inspection record is a regulated record. Its content never changes; the only change is
-- the supersede link (IN2: recorded -> superseded with superseded_by and superseded_at); a superseded record never changes.
CREATE FUNCTION app.tg_inspection_record_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE keep text[] := ARRAY['state','superseded_by','superseded_at','row_version','updated_at','updated_by'];
BEGIN
  IF OLD.state = 'superseded' THEN
    RAISE EXCEPTION 'inspection record % is superseded and cannot change', OLD.id USING ERRCODE = 'WW001';
  END IF;
  IF (to_jsonb(NEW) - keep) IS DISTINCT FROM (to_jsonb(OLD) - keep) THEN
    RAISE EXCEPTION 'inspection record % is a recorded regulated record; its content cannot change (record an addendum)', OLD.id USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_inspection_record_frozen BEFORE UPDATE ON app.inspection_record
  FOR EACH ROW EXECUTE FUNCTION app.tg_inspection_record_frozen();

-- ---------------------------------------------------------------- 12. inspection_reading (insert-only)
CREATE TABLE app.inspection_reading (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  record_id uuid NOT NULL,
  step_id uuid NOT NULL,
  sequence integer CHECK (sequence >= 1) NOT NULL,
  step_type text CHECK (step_type IN ('check','number','text','photo','signature','pick_list')) NOT NULL,
  result text CHECK (result IN ('pending','passed','failed','done','skipped','not_applicable','nothing_found')) NOT NULL,
  label text CHECK (char_length(btrim(label)) BETWEEN 1 AND 200) NOT NULL,
  value_text text CHECK (value_text IS NULL OR char_length(value_text) BETWEEN 1 AND 4000),
  value_number numeric,
  unit text CHECK (unit IS NULL OR char_length(unit) BETWEEN 1 AND 60),
  tolerance_min numeric,
  tolerance_max numeric,
  in_tolerance boolean,
  note text CHECK (note IS NULL OR char_length(note) BETWEEN 1 AND 2000),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.inspection_reading ADD CONSTRAINT pk_inspection_reading PRIMARY KEY (org_id, id);
ALTER TABLE app.inspection_reading ADD CONSTRAINT uq_inspection_reading_step UNIQUE (org_id, record_id, step_id);
-- IN1: every reading has a unit
ALTER TABLE app.inspection_reading ADD CONSTRAINT ck_inspection_reading_unit CHECK (value_number IS NULL OR unit IS NOT NULL);
ALTER TABLE app.inspection_reading ADD CONSTRAINT ck_inspection_reading_tolerance CHECK (tolerance_min IS NULL OR tolerance_max IS NULL OR tolerance_min <= tolerance_max);
ALTER TABLE app.inspection_reading ADD CONSTRAINT fk_inspection_reading_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.inspection_reading ADD CONSTRAINT fk_inspection_reading_record_id FOREIGN KEY (org_id, record_id) REFERENCES app.inspection_record (org_id, id);
ALTER TABLE app.inspection_reading ADD CONSTRAINT fk_inspection_reading_step_id FOREIGN KEY (org_id, step_id) REFERENCES app.work_order_step (org_id, id);
CREATE INDEX ix_inspection_reading_record_id ON app.inspection_reading (org_id, record_id, sequence);
CREATE INDEX ix_inspection_reading_step_id ON app.inspection_reading (org_id, step_id);
ALTER TABLE app.inspection_reading ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.inspection_reading FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.inspection_reading AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.inspection_reading FROM PUBLIC;
GRANT SELECT, INSERT ON app.inspection_reading TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.inspection_reading FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.inspection_reading FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.inspection_reading FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.inspection_reading FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('record_id');
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.inspection_reading FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();
