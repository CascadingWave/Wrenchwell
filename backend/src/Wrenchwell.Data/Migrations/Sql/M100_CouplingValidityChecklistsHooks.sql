-- M100 (Run 9 round R6: PEN-41 to PEN-47, AM-18, AM-19, AM-20, AM-24, RS-19; Functional Spec Pack enablement R6, Addendum D18, D19, D28 to
-- D30; migration range M100 to M109 per ruling K658; ALL R6 schema in this one migration, forks K704 to K716). M001-M099 are frozen. Changes to
-- existing tables are additive, or widenings that restate every earlier value:
--   app.checklist_template_attachment: pack_flag_definition_id (PEN-43); target_kind gains pack_flag (the three earlier kinds kept) and
--        ck_checklist_template_attachment_target is re-created with the fourth target column.
--   app.checklist_template_step: limit_key, on_out_of_range (PEN-44).
--   app.work_order_step: limit_key, on_out_of_range (snapshot, immutable: tg_immutable_keys re-created with the full earlier list plus the two,
--        K5 A9) and instrument_asset_id, instrument_reason (PEN-45: result-side, set with the result, never in the immutable list).
--   app.inspection_reading: instrument_asset_id, instrument_reason (PEN-45; the table stays insert-only, tg_reject_update and no UPDATE grant).
--   app.part: food_grade (RS-19: a plain attribute, null = not recorded).
--   app.reminder_log.item_type: derived_validity and timed_entry (the twelve values of M099 restated).
-- New tables (org-owned conventions: composite key, UUIDv7 id, FORCE RLS ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no DELETE grant,
-- tg_bump_row_version, tg_reject_delete, tg_reject_truncate): asset_coupling, derived_validity, checklist_limit_set, part_flag_check,
-- part_check_warning (append-only), timed_entry_plan, record_timed_entry (append-only). Append-only tables grant UPDATE so a statement reaching
-- no row answers 0 rows (RLS) and tg_reject_update refuses any row it would change (the K675 pattern).
-- No extension (K5 A3): the coupling pair guard is the constraint trigger ctrg_asset_coupling_no_overlap with a transaction advisory lock per
-- pair (23P01, the M053 ctrg_person_availability_no_overlap pattern). Polymorphic parents: timed_entry_plan names its parent by
-- parent_kind/parent_id AND by one typed nullable key (work_order_id or pack_record_id, composite FKs; ck_timed_entry_plan_parent ties them),
-- fork K712 (retention and isolation follow the typed key); derived_validity.record_id names a pack record or an inspection instance by
-- source_kind (a BEFORE trigger checks it against the organization's own rows, 23503; another organization's row is left to the policy).
-- Locks: ADD COLUMN without default or with a constant default (catalog only); CHECK swaps are added NOT VALID and validated after.

-- ================================================================ 1. app.asset_coupling (PEN-41, PK7, D19)
CREATE TABLE app.asset_coupling (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  asset_lo_id uuid NOT NULL,
  asset_hi_id uuid NOT NULL,
  started_on date NOT NULL,
  ended_on date,
  coupling_kind_value_id uuid,
  note text CHECK (note IS NULL OR char_length(btrim(note)) BETWEEN 1 AND 500),
  ended_by uuid,
  end_reason text CHECK (end_reason IS NULL OR char_length(btrim(end_reason)) BETWEEN 1 AND 1000),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.asset_coupling ADD CONSTRAINT pk_asset_coupling PRIMARY KEY (org_id, id);
-- the pair is stored once, the lower id first (an asset is never coupled to itself)
ALTER TABLE app.asset_coupling ADD CONSTRAINT ck_asset_coupling_order CHECK (asset_lo_id < asset_hi_id);
ALTER TABLE app.asset_coupling ADD CONSTRAINT ck_asset_coupling_range CHECK (ended_on IS NULL OR ended_on >= started_on);
ALTER TABLE app.asset_coupling ADD CONSTRAINT fk_asset_coupling_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.asset_coupling ADD CONSTRAINT fk_asset_coupling_asset_lo_id FOREIGN KEY (org_id, asset_lo_id) REFERENCES app.asset (org_id, id);
ALTER TABLE app.asset_coupling ADD CONSTRAINT fk_asset_coupling_asset_hi_id FOREIGN KEY (org_id, asset_hi_id) REFERENCES app.asset (org_id, id);
ALTER TABLE app.asset_coupling ADD CONSTRAINT fk_asset_coupling_coupling_kind_value_id FOREIGN KEY (org_id, coupling_kind_value_id) REFERENCES app.config_list_value (org_id, id);
ALTER TABLE app.asset_coupling ADD CONSTRAINT fk_asset_coupling_ended_by FOREIGN KEY (org_id, ended_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_asset_coupling_pair ON app.asset_coupling (org_id, asset_lo_id, asset_hi_id, started_on);
CREATE INDEX ix_asset_coupling_asset_hi_id ON app.asset_coupling (org_id, asset_hi_id);
CREATE INDEX ix_asset_coupling_coupling_kind_value_id ON app.asset_coupling (org_id, coupling_kind_value_id) WHERE coupling_kind_value_id IS NOT NULL;
CREATE INDEX ix_asset_coupling_ended_by ON app.asset_coupling (org_id, ended_by) WHERE ended_by IS NOT NULL;
ALTER TABLE app.asset_coupling ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.asset_coupling FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.asset_coupling AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.asset_coupling FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.asset_coupling TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.asset_coupling FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.asset_coupling FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.asset_coupling FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.asset_coupling FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('asset_lo_id', 'asset_hi_id', 'created_at', 'created_by');
-- PEN-41-AC2, AC6 (no extension, K5 A3): the periods of one pair never overlap (inclusive dates; an open end runs on); serialised per pair by a
-- transaction advisory lock (READ COMMITTED: the second writer waits, then sees the first one's row and is refused 23P01)
CREATE FUNCTION app.ctrg_asset_coupling_no_overlap() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  PERFORM pg_advisory_xact_lock(hashtextextended('asset_coupling:' || NEW.org_id::text || ':' || NEW.asset_lo_id::text || ':' || NEW.asset_hi_id::text, 0));
  IF EXISTS (SELECT 1 FROM app.asset_coupling c
             WHERE c.org_id = NEW.org_id AND c.asset_lo_id = NEW.asset_lo_id AND c.asset_hi_id = NEW.asset_hi_id AND c.id <> NEW.id
               AND daterange(c.started_on, c.ended_on, '[]') && daterange(NEW.started_on, NEW.ended_on, '[]')) THEN
    RAISE EXCEPTION 'assets % and % are already coupled for an overlapping period', NEW.asset_lo_id, NEW.asset_hi_id
      USING ERRCODE = '23P01', CONSTRAINT = 'ctrg_asset_coupling_no_overlap';
  END IF;
  RETURN NULL;
END $$;
CREATE CONSTRAINT TRIGGER ctrg_asset_coupling_no_overlap AFTER INSERT OR UPDATE ON app.asset_coupling
  FOR EACH ROW EXECUTE FUNCTION app.ctrg_asset_coupling_no_overlap();

-- ================================================================ 2. app.derived_validity (PEN-42, D30: derived only, superseded never edited)
CREATE TABLE app.derived_validity (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  asset_id uuid NOT NULL,
  site_id uuid NOT NULL,
  record_type text CHECK (record_type ~ '^[a-z][a-z0-9_]{0,99}$') NOT NULL,
  series_key text CHECK (char_length(series_key) BETWEEN 1 AND 200) NOT NULL,
  source_kind text CHECK (source_kind IN ('pack_record','inspection_instance')) NOT NULL,
  record_id uuid NOT NULL,
  derivation_code text CHECK (derivation_code IN ('inspection_hard_max','end_of_month_plus_months','performed_plus_days')) NOT NULL,
  performed_on date NOT NULL,
  valid_through date NOT NULL,
  rule_inputs jsonb DEFAULT '{}'::jsonb CHECK (jsonb_typeof(rule_inputs) = 'object') NOT NULL,
  state text DEFAULT 'current' CHECK (state IN ('current','superseded')) NOT NULL,
  superseded_by_id uuid,
  superseded_at timestamptz,
  derived_at timestamptz DEFAULT now() NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.derived_validity ADD CONSTRAINT pk_derived_validity PRIMARY KEY (org_id, id);
ALTER TABLE app.derived_validity ADD CONSTRAINT ck_derived_validity_superseded CHECK ((state = 'superseded') = (superseded_at IS NOT NULL) AND (superseded_by_id IS NULL OR state = 'superseded'));
ALTER TABLE app.derived_validity ADD CONSTRAINT ck_derived_validity_dates CHECK (valid_through >= performed_on);
ALTER TABLE app.derived_validity ADD CONSTRAINT fk_derived_validity_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.derived_validity ADD CONSTRAINT fk_derived_validity_asset_id FOREIGN KEY (org_id, asset_id) REFERENCES app.asset (org_id, id);
ALTER TABLE app.derived_validity ADD CONSTRAINT fk_derived_validity_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.derived_validity ADD CONSTRAINT fk_derived_validity_superseded_by_id FOREIGN KEY (org_id, superseded_by_id) REFERENCES app.derived_validity (org_id, id);
-- one current valid-through per asset and series (a record type, or one inspection schedule)
CREATE UNIQUE INDEX ux_derived_validity_current ON app.derived_validity (org_id, asset_id, record_type, series_key) WHERE state = 'current';
CREATE INDEX ix_derived_validity_asset_id ON app.derived_validity (org_id, asset_id, derived_at);
CREATE INDEX ix_derived_validity_record ON app.derived_validity (org_id, source_kind, record_id);
CREATE INDEX ix_derived_validity_site_id ON app.derived_validity (org_id, site_id);
CREATE INDEX ix_derived_validity_superseded_by_id ON app.derived_validity (org_id, superseded_by_id) WHERE superseded_by_id IS NOT NULL;
ALTER TABLE app.derived_validity ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.derived_validity FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.derived_validity AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.derived_validity FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.derived_validity TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.derived_validity FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.derived_validity FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.derived_validity FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
-- PEN-42-AC4 (D30): the derived facts never change once written (WW003, tg_derived_validity_frozen, named tg_a_ so it fires before the row version check); a correction is a new row that supersedes this one
CREATE TRIGGER tg_a_derived_validity_frozen BEFORE UPDATE ON app.derived_validity FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'asset_id', 'site_id', 'record_type', 'series_key', 'source_kind', 'record_id', 'derivation_code', 'performed_on', 'valid_through', 'rule_inputs', 'derived_at',
  'created_at', 'created_by');
-- a superseded row stays superseded; the successor is named once
CREATE FUNCTION app.tg_derived_validity_state() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.state = 'superseded' AND NEW.state <> 'superseded' THEN
    RAISE EXCEPTION 'derived validity % is superseded and cannot become current again', OLD.id USING ERRCODE = 'WW001', CONSTRAINT = 'tg_derived_validity_frozen';
  END IF;
  IF OLD.superseded_by_id IS NOT NULL AND NEW.superseded_by_id IS DISTINCT FROM OLD.superseded_by_id THEN
    RAISE EXCEPTION 'derived validity % already names its successor', OLD.id USING ERRCODE = 'WW001', CONSTRAINT = 'tg_derived_validity_frozen';
  END IF;
  IF OLD.superseded_at IS NOT NULL AND NEW.superseded_at IS DISTINCT FROM OLD.superseded_at THEN
    RAISE EXCEPTION 'derived validity %: the supersession time never changes', OLD.id USING ERRCODE = 'WW001', CONSTRAINT = 'tg_derived_validity_frozen';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_derived_validity_state BEFORE UPDATE ON app.derived_validity FOR EACH ROW EXECUTE FUNCTION app.tg_derived_validity_state();
-- RS isolation (polymorphic source): the source is a pack record or an inspection instance of the row's own organization (23503); a row of
-- another organization than the context is left to the policy (42501)
CREATE FUNCTION app.tg_derived_validity_source_org() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.org_id IS DISTINCT FROM NULLIF(current_setting('app.org_id', true), '')::uuid THEN
    RETURN NEW;
  END IF;
  IF (NEW.source_kind = 'pack_record' AND NOT EXISTS (SELECT 1 FROM app.pack_record r WHERE r.org_id = NEW.org_id AND r.id = NEW.record_id))
     OR (NEW.source_kind = 'inspection_instance' AND NOT EXISTS (SELECT 1 FROM app.inspection_instance i WHERE i.org_id = NEW.org_id AND i.id = NEW.record_id)) THEN
    RAISE EXCEPTION 'derived validity %: source % is not a % of the organization', NEW.id, NEW.record_id, NEW.source_kind
      USING ERRCODE = '23503', CONSTRAINT = 'ck_derived_validity_source_org';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_derived_validity_source_org BEFORE INSERT ON app.derived_validity FOR EACH ROW EXECUTE FUNCTION app.tg_derived_validity_source_org();

-- ================================================================ 3. checklists: attach by pack flag (PEN-43) and limit sets (PEN-44)
ALTER TABLE app.checklist_template_attachment ADD COLUMN pack_flag_definition_id uuid;
ALTER TABLE app.checklist_template_attachment DROP CONSTRAINT checklist_template_attachment_target_kind_check;
ALTER TABLE app.checklist_template_attachment ADD CONSTRAINT checklist_template_attachment_target_kind_check CHECK (target_kind IN ('work_order_type','asset_class','asset','pack_flag')) NOT VALID;
ALTER TABLE app.checklist_template_attachment VALIDATE CONSTRAINT checklist_template_attachment_target_kind_check;
ALTER TABLE app.checklist_template_attachment DROP CONSTRAINT ck_checklist_template_attachment_target;
ALTER TABLE app.checklist_template_attachment ADD CONSTRAINT ck_checklist_template_attachment_target CHECK (num_nonnulls(type_value_id, asset_class_id, asset_id, pack_flag_definition_id) = 1
  AND (target_kind <> 'work_order_type' OR type_value_id IS NOT NULL) AND (target_kind <> 'asset_class' OR asset_class_id IS NOT NULL)
  AND (target_kind <> 'asset' OR asset_id IS NOT NULL) AND (target_kind <> 'pack_flag' OR pack_flag_definition_id IS NOT NULL)) NOT VALID;
ALTER TABLE app.checklist_template_attachment VALIDATE CONSTRAINT ck_checklist_template_attachment_target;
ALTER TABLE app.checklist_template_attachment ADD CONSTRAINT fk_checklist_template_attachment_pack_flag_definition_id FOREIGN KEY (pack_flag_definition_id) REFERENCES platform.pack_flag_definition (id);
-- one active flag rule per template and definition (the M037 unique index covers the three earlier targets)
CREATE UNIQUE INDEX ux_checklist_template_attachment_flag ON app.checklist_template_attachment (org_id, template_id, pack_flag_definition_id) WHERE active AND pack_flag_definition_id IS NOT NULL;
CREATE INDEX ix_checklist_template_attachment_pack_flag_definition_id ON app.checklist_template_attachment (pack_flag_definition_id) WHERE pack_flag_definition_id IS NOT NULL;

ALTER TABLE app.checklist_template_step ADD COLUMN limit_key text CONSTRAINT ck_checklist_template_step_limit_key CHECK (limit_key IS NULL OR limit_key ~ '^[a-z][a-z0-9_]{0,79}$');
ALTER TABLE app.checklist_template_step ADD COLUMN on_out_of_range text NOT NULL DEFAULT 'none' CONSTRAINT ck_checklist_template_step_on_out_of_range CHECK (on_out_of_range IN ('none','notify','follow_up','follow_up_and_notify'));
-- a limit key and an out-of-range action belong to a number step
ALTER TABLE app.checklist_template_step ADD CONSTRAINT ck_checklist_template_step_limit CHECK (step_type = 'number' OR (limit_key IS NULL AND on_out_of_range = 'none')) NOT VALID;
ALTER TABLE app.checklist_template_step VALIDATE CONSTRAINT ck_checklist_template_step_limit;

CREATE TABLE app.checklist_limit_set (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  source_kind text CHECK (source_kind IN ('asset_class','pack')) NOT NULL,
  asset_class_id uuid,
  pack_code text CHECK (pack_code IS NULL OR pack_code ~ '^[a-z][a-z0-9_]{0,59}$'),
  limit_key text CHECK (limit_key ~ '^[a-z][a-z0-9_]{0,79}$') NOT NULL,
  min_value numeric,
  max_value numeric,
  unit_value_id uuid,
  effective_from date NOT NULL,
  citation text CHECK (citation IS NULL OR char_length(btrim(citation)) BETWEEN 1 AND 500),
  replaces_id uuid,
  retired_at timestamptz,
  retired_by uuid,
  retire_reason text CHECK (retire_reason IS NULL OR char_length(btrim(retire_reason)) BETWEEN 1 AND 1000),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.checklist_limit_set ADD CONSTRAINT pk_checklist_limit_set PRIMARY KEY (org_id, id);
ALTER TABLE app.checklist_limit_set ADD CONSTRAINT ck_checklist_limit_set_source CHECK (
  (source_kind = 'asset_class' AND asset_class_id IS NOT NULL AND pack_code IS NULL) OR (source_kind = 'pack' AND pack_code IS NOT NULL AND asset_class_id IS NULL));
-- PEN-44-AC4: a minimum, a maximum or both; the minimum never above the maximum
ALTER TABLE app.checklist_limit_set ADD CONSTRAINT ck_checklist_limit_set_range CHECK ((min_value IS NOT NULL OR max_value IS NOT NULL) AND (min_value IS NULL OR max_value IS NULL OR min_value <= max_value));
ALTER TABLE app.checklist_limit_set ADD CONSTRAINT ck_checklist_limit_set_retired CHECK ((retired_at IS NULL) = (retired_by IS NULL));
ALTER TABLE app.checklist_limit_set ADD CONSTRAINT fk_checklist_limit_set_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.checklist_limit_set ADD CONSTRAINT fk_checklist_limit_set_asset_class_id FOREIGN KEY (org_id, asset_class_id) REFERENCES app.asset_class (org_id, id);
ALTER TABLE app.checklist_limit_set ADD CONSTRAINT fk_checklist_limit_set_unit_value_id FOREIGN KEY (org_id, unit_value_id) REFERENCES app.config_list_value (org_id, id);
ALTER TABLE app.checklist_limit_set ADD CONSTRAINT fk_checklist_limit_set_replaces_id FOREIGN KEY (org_id, replaces_id) REFERENCES app.checklist_limit_set (org_id, id);
ALTER TABLE app.checklist_limit_set ADD CONSTRAINT fk_checklist_limit_set_retired_by FOREIGN KEY (org_id, retired_by) REFERENCES app.app_user (org_id, id);
-- one live set per source and key (an update retires the old row and inserts the new one in one transaction)
CREATE UNIQUE INDEX ux_checklist_limit_set_live ON app.checklist_limit_set (org_id, source_kind, COALESCE(asset_class_id::text, pack_code), limit_key) WHERE retired_at IS NULL;
CREATE INDEX ix_checklist_limit_set_asset_class_id ON app.checklist_limit_set (org_id, asset_class_id) WHERE asset_class_id IS NOT NULL;
CREATE INDEX ix_checklist_limit_set_unit_value_id ON app.checklist_limit_set (org_id, unit_value_id) WHERE unit_value_id IS NOT NULL;
CREATE INDEX ix_checklist_limit_set_replaces_id ON app.checklist_limit_set (org_id, replaces_id) WHERE replaces_id IS NOT NULL;
CREATE INDEX ix_checklist_limit_set_retired_by ON app.checklist_limit_set (org_id, retired_by) WHERE retired_by IS NOT NULL;
ALTER TABLE app.checklist_limit_set ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.checklist_limit_set FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.checklist_limit_set AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.checklist_limit_set FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.checklist_limit_set TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.checklist_limit_set FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.checklist_limit_set FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.checklist_limit_set FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
-- PEN-44-AC3: a stored limit never changes; a change is a new row (the old one retired), so orders keep the limits they were created with
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.checklist_limit_set FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'source_kind', 'asset_class_id', 'pack_code', 'limit_key', 'min_value', 'max_value', 'unit_value_id', 'effective_from', 'citation', 'replaces_id', 'created_at', 'created_by');
CREATE TRIGGER tg_b_checklist_limit_set_write_once BEFORE UPDATE ON app.checklist_limit_set FOR EACH ROW EXECUTE FUNCTION app.tg_r3_write_once('retired_at', 'retired_by');

-- ================================================================ 4. app.work_order_step and app.inspection_reading (PEN-44, PEN-45)
ALTER TABLE app.work_order_step ADD COLUMN limit_key text CONSTRAINT ck_work_order_step_limit_key CHECK (limit_key IS NULL OR limit_key ~ '^[a-z][a-z0-9_]{0,79}$');
ALTER TABLE app.work_order_step ADD COLUMN on_out_of_range text NOT NULL DEFAULT 'none' CONSTRAINT ck_work_order_step_on_out_of_range CHECK (on_out_of_range IN ('none','notify','follow_up','follow_up_and_notify'));
ALTER TABLE app.work_order_step ADD COLUMN instrument_asset_id uuid;
ALTER TABLE app.work_order_step ADD COLUMN instrument_reason text CONSTRAINT ck_work_order_step_instrument_reason CHECK (instrument_reason IS NULL OR char_length(btrim(instrument_reason)) BETWEEN 1 AND 1000);
ALTER TABLE app.work_order_step ADD CONSTRAINT ck_work_order_step_instrument CHECK (instrument_reason IS NULL OR instrument_asset_id IS NOT NULL);
ALTER TABLE app.work_order_step ADD CONSTRAINT fk_work_order_step_instrument_asset_id FOREIGN KEY (org_id, instrument_asset_id) REFERENCES app.asset (org_id, id);
CREATE INDEX ix_work_order_step_instrument_asset_id ON app.work_order_step (org_id, instrument_asset_id, occurred_at) WHERE instrument_asset_id IS NOT NULL;
-- K5 A9: the snapshot list re-created with every earlier column plus the limit snapshot (the instrument is result-side, PEN-45)
DROP TRIGGER tg_immutable_keys ON app.work_order_step;
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_order_step FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'work_order_id', 'work_order_asset_id', 'sequence', 'source_template_id', 'source_version_id', 'source_step_id', 'step_type', 'label',
  'help_text', 'required', 'before_start', 'block_mode', 'unit_id', 'min_value', 'max_value', 'meter_id', 'max_length', 'min_count',
  'allow_before_after', 'meaning_id', 'signer_role_id', 'choices', 'on_fail', 'notify_role_ids', 'notify_user_ids', 'follow_up_type_id',
  'offer_out_of_service', 'created_at', 'created_by', 'limit_key', 'on_out_of_range');

ALTER TABLE app.inspection_reading ADD COLUMN instrument_asset_id uuid;
ALTER TABLE app.inspection_reading ADD COLUMN instrument_reason text CONSTRAINT ck_inspection_reading_instrument_reason CHECK (instrument_reason IS NULL OR char_length(btrim(instrument_reason)) BETWEEN 1 AND 1000);
ALTER TABLE app.inspection_reading ADD CONSTRAINT fk_inspection_reading_instrument_asset_id FOREIGN KEY (org_id, instrument_asset_id) REFERENCES app.asset (org_id, id);
CREATE INDEX ix_inspection_reading_instrument_asset_id ON app.inspection_reading (org_id, instrument_asset_id) WHERE instrument_asset_id IS NOT NULL;

-- ================================================================ 5. part checks (PEN-46, RS-19, AM-18)
ALTER TABLE app.part ADD COLUMN food_grade boolean;

CREATE TABLE app.part_flag_check (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  pack_code text CHECK (pack_code ~ '^[a-z][a-z0-9_]{0,59}$') NOT NULL,
  part_attribute text CHECK (part_attribute IN ('food_grade')) NOT NULL,
  required_value boolean NOT NULL,
  target_flag_code text CHECK (char_length(target_flag_code) BETWEEN 1 AND 60) NOT NULL,
  applies_to text CHECK (applies_to IN ('asset','storeroom')) NOT NULL,
  on_events text[] CHECK (cardinality(on_events) BETWEEN 1 AND 2 AND on_events <@ ARRAY['issue','receipt']::text[]) NOT NULL,
  message text CHECK (char_length(btrim(message)) BETWEEN 1 AND 500) NOT NULL,
  active boolean DEFAULT true NOT NULL,
  retired_at timestamptz,
  retired_by uuid,
  retire_reason text CHECK (retire_reason IS NULL OR char_length(btrim(retire_reason)) BETWEEN 1 AND 1000),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.part_flag_check ADD CONSTRAINT pk_part_flag_check PRIMARY KEY (org_id, id);
ALTER TABLE app.part_flag_check ADD CONSTRAINT ck_part_flag_check_retired CHECK ((retired_at IS NULL) = (retired_by IS NULL) AND (retired_at IS NULL OR NOT active));
ALTER TABLE app.part_flag_check ADD CONSTRAINT fk_part_flag_check_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.part_flag_check ADD CONSTRAINT fk_part_flag_check_retired_by FOREIGN KEY (org_id, retired_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_part_flag_check_active ON app.part_flag_check (org_id, part_attribute) WHERE active;
CREATE INDEX ix_part_flag_check_retired_by ON app.part_flag_check (org_id, retired_by) WHERE retired_by IS NOT NULL;
ALTER TABLE app.part_flag_check ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.part_flag_check FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.part_flag_check AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.part_flag_check FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.part_flag_check TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.part_flag_check FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.part_flag_check FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.part_flag_check FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.part_flag_check FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('part_attribute', 'created_at', 'created_by');
CREATE TRIGGER tg_b_part_flag_check_write_once BEFORE UPDATE ON app.part_flag_check FOR EACH ROW EXECUTE FUNCTION app.tg_r3_write_once('retired_at', 'retired_by');

CREATE TABLE app.part_check_warning (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  check_id uuid NOT NULL,
  part_id uuid NOT NULL,
  event text CHECK (event IN ('issue','receipt')) NOT NULL,
  target_kind text CHECK (target_kind IN ('asset','storeroom')) NOT NULL,
  target_id uuid NOT NULL,
  site_id uuid NOT NULL,
  work_order_id uuid,
  movement_kind text CHECK (movement_kind IN ('work_order_issue','stock_receive','purchase_receipt','transfer_receive')) NOT NULL,
  message text CHECK (char_length(btrim(message)) BETWEEN 1 AND 500) NOT NULL,
  reason text CHECK (char_length(btrim(reason)) BETWEEN 3 AND 1000) NOT NULL,
  acknowledged_by uuid NOT NULL,
  acknowledged_at timestamptz NOT NULL,
  client_operation_id text CHECK (char_length(client_operation_id) BETWEEN 1 AND 200) NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.part_check_warning ADD CONSTRAINT pk_part_check_warning PRIMARY KEY (org_id, id);
-- PEN-46-AC4: one warning per movement (client operation), check, part and target (a retry stores nothing more)
ALTER TABLE app.part_check_warning ADD CONSTRAINT ux_part_check_warning_operation UNIQUE (org_id, client_operation_id, check_id, part_id, target_id);
ALTER TABLE app.part_check_warning ADD CONSTRAINT fk_part_check_warning_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.part_check_warning ADD CONSTRAINT fk_part_check_warning_check_id FOREIGN KEY (org_id, check_id) REFERENCES app.part_flag_check (org_id, id);
ALTER TABLE app.part_check_warning ADD CONSTRAINT fk_part_check_warning_part_id FOREIGN KEY (org_id, part_id) REFERENCES app.part (org_id, id);
ALTER TABLE app.part_check_warning ADD CONSTRAINT fk_part_check_warning_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.part_check_warning ADD CONSTRAINT fk_part_check_warning_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.part_check_warning ADD CONSTRAINT fk_part_check_warning_acknowledged_by FOREIGN KEY (org_id, acknowledged_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_part_check_warning_check_id ON app.part_check_warning (org_id, check_id);
CREATE INDEX ix_part_check_warning_part_id ON app.part_check_warning (org_id, part_id, acknowledged_at);
CREATE INDEX ix_part_check_warning_site_id ON app.part_check_warning (org_id, site_id);
CREATE INDEX ix_part_check_warning_work_order_id ON app.part_check_warning (org_id, work_order_id) WHERE work_order_id IS NOT NULL;
CREATE INDEX ix_part_check_warning_acknowledged_by ON app.part_check_warning (org_id, acknowledged_by);
ALTER TABLE app.part_check_warning ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.part_check_warning FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.part_check_warning AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.part_check_warning FROM PUBLIC;
-- append-only: UPDATE is granted so a statement reaching no row answers 0 rows (RLS), and tg_reject_update refuses any row it would change
GRANT SELECT, INSERT, UPDATE ON app.part_check_warning TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.part_check_warning FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.part_check_warning FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.part_check_warning FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.part_check_warning FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();

-- ================================================================ 6. timed entries (PEN-47, SAF-47a/b)
-- the parent record is closed: a work order that is closed or cancelled, a pack record with closed_at (read with the caller's rights; RLS)
CREATE FUNCTION app.record_is_closed(p_kind text, p_id uuid) RETURNS boolean LANGUAGE sql STABLE AS $$
  SELECT CASE p_kind
    WHEN 'work_order' THEN EXISTS (SELECT 1 FROM app.work_order w WHERE w.id = p_id AND w.status IN ('closed','cancelled'))
    WHEN 'pack_record' THEN EXISTS (SELECT 1 FROM app.pack_record r WHERE r.id = p_id AND r.closed_at IS NOT NULL)
    ELSE false
  END
$$;
GRANT EXECUTE ON FUNCTION app.record_is_closed(text, uuid) TO ww_app;

CREATE TABLE app.timed_entry_plan (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  parent_kind text CHECK (parent_kind IN ('work_order','pack_record')) NOT NULL,
  parent_id uuid NOT NULL,
  work_order_id uuid,
  pack_record_id uuid,
  site_id uuid NOT NULL,
  plan_key text CHECK (plan_key ~ '^[a-z][a-z0-9_]{0,59}$') NOT NULL,
  started_at timestamptz NOT NULL,
  interval_minutes integer CHECK (interval_minutes BETWEEN 1 AND 1440) NOT NULL,
  slot_count integer CHECK (slot_count BETWEEN 1 AND 500) NOT NULL,
  grace_minutes integer DEFAULT 0 CHECK (grace_minutes BETWEEN 0 AND 120) NOT NULL,
  remind_user_id uuid,
  state text DEFAULT 'running' CHECK (state IN ('running','completed','ended_early','ended')) NOT NULL,
  ended_at timestamptz,
  ended_by uuid,
  end_reason text CHECK (end_reason IS NULL OR char_length(btrim(end_reason)) BETWEEN 1 AND 1000),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.timed_entry_plan ADD CONSTRAINT pk_timed_entry_plan PRIMARY KEY (org_id, id);
-- K712 (polymorphic parent): the typed key equals parent_id for its kind and the other typed key is empty
ALTER TABLE app.timed_entry_plan ADD CONSTRAINT ck_timed_entry_plan_parent CHECK (
  (parent_kind = 'work_order' AND work_order_id IS NOT NULL AND work_order_id = parent_id AND pack_record_id IS NULL)
  OR (parent_kind = 'pack_record' AND pack_record_id IS NOT NULL AND pack_record_id = parent_id AND work_order_id IS NULL));
ALTER TABLE app.timed_entry_plan ADD CONSTRAINT ck_timed_entry_plan_ended CHECK ((ended_at IS NULL) = (state IN ('running','completed')) AND (ended_by IS NULL OR ended_at IS NOT NULL));
ALTER TABLE app.timed_entry_plan ADD CONSTRAINT fk_timed_entry_plan_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.timed_entry_plan ADD CONSTRAINT fk_timed_entry_plan_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.timed_entry_plan ADD CONSTRAINT fk_timed_entry_plan_pack_record_id FOREIGN KEY (org_id, pack_record_id) REFERENCES app.pack_record (org_id, id);
ALTER TABLE app.timed_entry_plan ADD CONSTRAINT fk_timed_entry_plan_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.timed_entry_plan ADD CONSTRAINT fk_timed_entry_plan_remind_user_id FOREIGN KEY (org_id, remind_user_id) REFERENCES app.app_user (org_id, id);
-- PEN-47-AC7: one running plan per parent and key (a second start answers 409 timed_plan_running)
CREATE UNIQUE INDEX ux_timed_entry_plan_running ON app.timed_entry_plan (org_id, parent_kind, parent_id, plan_key) WHERE state = 'running';
CREATE INDEX ix_timed_entry_plan_parent ON app.timed_entry_plan (org_id, parent_kind, parent_id);
CREATE INDEX ix_timed_entry_plan_work_order_id ON app.timed_entry_plan (org_id, work_order_id) WHERE work_order_id IS NOT NULL;
CREATE INDEX ix_timed_entry_plan_pack_record_id ON app.timed_entry_plan (org_id, pack_record_id) WHERE pack_record_id IS NOT NULL;
CREATE INDEX ix_timed_entry_plan_site_id ON app.timed_entry_plan (org_id, site_id);
CREATE INDEX ix_timed_entry_plan_remind_user_id ON app.timed_entry_plan (org_id, remind_user_id) WHERE remind_user_id IS NOT NULL;
ALTER TABLE app.timed_entry_plan ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.timed_entry_plan FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.timed_entry_plan AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.timed_entry_plan FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.timed_entry_plan TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.timed_entry_plan FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.timed_entry_plan FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.timed_entry_plan FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.timed_entry_plan FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'parent_kind', 'parent_id', 'work_order_id', 'pack_record_id', 'site_id', 'plan_key', 'started_at', 'interval_minutes', 'slot_count', 'grace_minutes', 'created_at', 'created_by');
-- a plan that ended never runs again
CREATE FUNCTION app.tg_timed_entry_plan_state() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.state <> 'running' AND NEW.state IS DISTINCT FROM OLD.state THEN
    RAISE EXCEPTION 'timed entry plan % is % and cannot change its state', OLD.id, OLD.state USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_timed_entry_plan_state BEFORE UPDATE ON app.timed_entry_plan FOR EACH ROW EXECUTE FUNCTION app.tg_timed_entry_plan_state();

CREATE TABLE app.record_timed_entry (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  plan_id uuid NOT NULL,
  slot_no integer CHECK (slot_no IS NULL OR slot_no BETWEEN 1 AND 500),
  due_at timestamptz,
  occurred_at timestamptz NOT NULL,
  recorded_at timestamptz NOT NULL,
  timeliness text CHECK (timeliness IN ('on_time','late')) NOT NULL,
  is_addendum boolean DEFAULT false NOT NULL,
  addendum_reason text,
  note text CHECK (note IS NULL OR char_length(btrim(note)) BETWEEN 1 AND 2000),
  recorded_by uuid NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.record_timed_entry ADD CONSTRAINT pk_record_timed_entry PRIMARY KEY (org_id, id);
-- PEN-47-AC3 (SAF-47b): an addendum carries its reason (3 characters or more); a primary entry has none
ALTER TABLE app.record_timed_entry ADD CONSTRAINT ck_record_timed_entry_addendum CHECK (
  is_addendum = (addendum_reason IS NOT NULL) AND (addendum_reason IS NULL OR char_length(btrim(addendum_reason)) BETWEEN 3 AND 1000));
ALTER TABLE app.record_timed_entry ADD CONSTRAINT ck_record_timed_entry_slot CHECK ((slot_no IS NULL) = (due_at IS NULL));
ALTER TABLE app.record_timed_entry ADD CONSTRAINT fk_record_timed_entry_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.record_timed_entry ADD CONSTRAINT fk_record_timed_entry_plan_id FOREIGN KEY (org_id, plan_id) REFERENCES app.timed_entry_plan (org_id, id);
ALTER TABLE app.record_timed_entry ADD CONSTRAINT fk_record_timed_entry_recorded_by FOREIGN KEY (org_id, recorded_by) REFERENCES app.app_user (org_id, id);
-- PEN-47-AC7: one primary entry per slot (two devices at once: one wins, the other 23505 -> 409 timed_entry_slot_taken)
CREATE UNIQUE INDEX ux_record_timed_entry_slot ON app.record_timed_entry (org_id, plan_id, slot_no) WHERE NOT is_addendum AND slot_no IS NOT NULL;
CREATE INDEX ix_record_timed_entry_plan_id ON app.record_timed_entry (org_id, plan_id, recorded_at);
CREATE INDEX ix_record_timed_entry_recorded_by ON app.record_timed_entry (org_id, recorded_by);
ALTER TABLE app.record_timed_entry ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.record_timed_entry FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.record_timed_entry AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.record_timed_entry FROM PUBLIC;
-- append-only: UPDATE is granted so a statement reaching no row answers 0 rows (RLS), and tg_reject_update refuses any row it would change
GRANT SELECT, INSERT, UPDATE ON app.record_timed_entry TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.record_timed_entry FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.record_timed_entry FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.record_timed_entry FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.record_timed_entry FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
-- PEN-47-AC3 (database floor): once the parent record is closed only an addendum is written (WW001); a row of another organization than the
-- context is left to the policy (42501)
CREATE FUNCTION app.tg_record_timed_entry_guard() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE p_kind text; p_id uuid;
BEGIN
  IF NEW.org_id IS DISTINCT FROM NULLIF(current_setting('app.org_id', true), '')::uuid THEN
    RETURN NEW;
  END IF;
  SELECT p.parent_kind, p.parent_id INTO p_kind, p_id FROM app.timed_entry_plan p WHERE p.org_id = NEW.org_id AND p.id = NEW.plan_id;
  IF p_kind IS NOT NULL AND NOT NEW.is_addendum AND app.record_is_closed(p_kind, p_id) THEN
    RAISE EXCEPTION 'the % % is closed: a timed entry is added as an addendum with a reason', p_kind, p_id USING ERRCODE = 'WW001', CONSTRAINT = 'tg_record_timed_entry_guard';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_record_timed_entry_guard BEFORE INSERT ON app.record_timed_entry FOR EACH ROW EXECUTE FUNCTION app.tg_record_timed_entry_guard();

-- ================================================================ 7. app.reminder_log item types (PEN-42, PEN-47; the full list restated)
ALTER TABLE app.reminder_log DROP CONSTRAINT reminder_log_item_type_check;
ALTER TABLE app.reminder_log ADD CONSTRAINT reminder_log_item_type_check CHECK (
  item_type IN ('pm_instance','pm_cycle','clock','inspection','vendor_insurance_certificate','stock_lot','calibration_record','clock_hours_warning','clock_escalation','qualification',
                'work_order_permit','controlled_document','derived_validity','timed_entry')) NOT VALID;
ALTER TABLE app.reminder_log VALIDATE CONSTRAINT reminder_log_item_type_check;
