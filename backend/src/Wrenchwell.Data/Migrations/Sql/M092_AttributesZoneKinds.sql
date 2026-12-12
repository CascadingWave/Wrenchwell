-- M092 (Run 9 round R2, part D: PEN-17 effective-dated attributes and site time zone edit kinds; Functional Spec Pack enablement R2 sections
-- 2.4, 3.4, 8; Addendum D21, D30; forks K516, K518). Additive only: M001-M091 are not edited.
-- 1. app.attribute_definition: an attribute a pack defines for a subject kind (asset, location_node), materialized as tenant reference
--    data when the organization switches the pack on. protected: only a person sets it (never AI, an import or a service account).
-- 2. app.attribute_value_history: the values of an attribute of one subject, effective-dated. edit_kind changed (a new value from a date;
--    one per subject, attribute and date) or correction (the value of an existing row was wrong: same effective date, a reason of 10 or
--    more characters, supersedes that row once; queues the recompute of what used it). Append-only except recompute_status. The subject
--    is polymorphic (no foreign key): checked by the insert trigger. recorded_by is the person, or the machine client of a non-protected
--    attribute (no foreign key to app_user, like created_by).
-- 3. app.site_timezone_history.edit_kind (changed | correction, default changed; a correction needs a reason of 10 or more characters).
--    A correction carries the effective instant of the row it corrects, so the one-row-per-instant key becomes a unique index on the
--    changed rows with the same name (uq_site_timezone_history_from).
-- 4. app.calc_run.input_sources: the structured source of an input taken from an attribute (PEN-17 reference, K500+ fork), so a
--    correction of the attribute finds the runs that used it.
-- Locks: two new, empty tables; ALTER TABLE ADD COLUMN with a constant default (no rewrite) on app.site_timezone_history and app.calc_run;
-- the unique constraint of app.site_timezone_history is replaced by an index of the same name (a short ACCESS EXCLUSIVE lock, small table).

-- ---------------------------------------------------------------- 1. attribute_definition
CREATE TABLE app.attribute_definition (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  pack_code text CHECK (pack_code IS NULL OR pack_code ~ '^[a-z][a-z0-9_]{1,59}$'),
  code text CHECK (code ~ '^[a-z][a-z0-9_]{0,59}$') NOT NULL,
  subject_kind text CHECK (subject_kind IN ('asset','location_node')) NOT NULL,
  label text CHECK (char_length(btrim(label)) BETWEEN 1 AND 200) NOT NULL,
  value_type text CHECK (value_type IN ('decimal','integer','text','date','bool','choice')) NOT NULL,
  scale smallint CHECK (scale IS NULL OR scale BETWEEN 0 AND 6),
  choices jsonb CHECK (choices IS NULL OR jsonb_typeof(choices) = 'array'),
  protected boolean DEFAULT false NOT NULL,
  effective_dated boolean DEFAULT true NOT NULL,
  active boolean DEFAULT true NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.attribute_definition ADD CONSTRAINT pk_attribute_definition PRIMARY KEY (org_id, id);
ALTER TABLE app.attribute_definition ADD CONSTRAINT uq_attribute_definition_code UNIQUE (org_id, subject_kind, code);
ALTER TABLE app.attribute_definition ADD CONSTRAINT ck_attribute_definition_shape CHECK (
  (value_type <> 'decimal' OR scale IS NOT NULL) AND (value_type <> 'choice' OR (choices IS NOT NULL AND jsonb_array_length(choices) >= 1)));
ALTER TABLE app.attribute_definition ADD CONSTRAINT fk_attribute_definition_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.attribute_definition ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.attribute_definition FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.attribute_definition AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.attribute_definition FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.attribute_definition TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.attribute_definition FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.attribute_definition FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.attribute_definition FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.attribute_definition FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'pack_code', 'code', 'subject_kind', 'value_type', 'created_at', 'created_by');

-- ---------------------------------------------------------------- 2. attribute_value_history
CREATE TABLE app.attribute_value_history (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  subject_kind text CHECK (subject_kind IN ('asset','location_node')) NOT NULL,
  subject_id uuid NOT NULL,
  attribute_code text CHECK (attribute_code ~ '^[a-z][a-z0-9_]{0,59}$') NOT NULL,
  value jsonb CHECK (jsonb_typeof(value) = 'string') NOT NULL,
  effective_from date NOT NULL,
  edit_kind text CHECK (edit_kind IN ('changed','correction')) NOT NULL,
  reason text CHECK (reason IS NULL OR char_length(btrim(reason)) BETWEEN 1 AND 1000),
  supersedes_id uuid,
  recompute_status text CHECK (recompute_status IS NULL OR recompute_status IN ('queued','done','failed')),
  recorded_by uuid NOT NULL,
  recorded_at timestamptz NOT NULL,
  actor_kind text DEFAULT 'human' CHECK (actor_kind IN ('human','import','rule','system','sync')) NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.attribute_value_history ADD CONSTRAINT pk_attribute_value_history PRIMARY KEY (org_id, id);
-- a row is superseded by at most one correction (PEN-17-AC6)
ALTER TABLE app.attribute_value_history ADD CONSTRAINT uq_attribute_value_history_supersedes UNIQUE (org_id, supersedes_id);
-- a correction names the row it corrects and says why (10 or more characters); a changed row supersedes nothing
ALTER TABLE app.attribute_value_history ADD CONSTRAINT ck_attribute_value_history_kind CHECK (
  (edit_kind = 'changed' AND supersedes_id IS NULL)
  OR (edit_kind = 'correction' AND supersedes_id IS NOT NULL AND reason IS NOT NULL AND char_length(btrim(reason)) >= 10));
ALTER TABLE app.attribute_value_history ADD CONSTRAINT fk_attribute_value_history_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.attribute_value_history ADD CONSTRAINT fk_attribute_value_history_supersedes_id FOREIGN KEY (org_id, supersedes_id) REFERENCES app.attribute_value_history (org_id, id);
-- one changed row per subject, attribute and date (PEN-17-AC3)
CREATE UNIQUE INDEX ux_attribute_value_history_changed ON app.attribute_value_history (org_id, subject_kind, subject_id, attribute_code, effective_from) WHERE edit_kind = 'changed';
CREATE INDEX ix_attribute_value_history_subject ON app.attribute_value_history (org_id, subject_kind, subject_id, attribute_code, effective_from);
CREATE INDEX ix_attribute_value_history_recorded_by ON app.attribute_value_history (org_id, recorded_by);
ALTER TABLE app.attribute_value_history ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.attribute_value_history FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.attribute_value_history AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.attribute_value_history FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.attribute_value_history TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.attribute_value_history FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.attribute_value_history FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.attribute_value_history FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
-- the subject exists in the organization; a correction keeps the effective date of the row it corrects; only recompute_status ever changes
CREATE FUNCTION app.tg_attribute_value_history_guard() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE target_from date;
BEGIN
  IF TG_OP = 'UPDATE' THEN
    IF (to_jsonb(NEW) - ARRAY['recompute_status','row_version','updated_at','updated_by']) IS DISTINCT FROM (to_jsonb(OLD) - ARRAY['recompute_status','row_version','updated_at','updated_by']) THEN
      RAISE EXCEPTION 'attribute value % is append-only (only its recompute status changes)', OLD.id USING ERRCODE = 'WW001', CONSTRAINT = 'ck_attribute_value_history_frozen';
    END IF;
    RETURN NEW;
  END IF;
  -- a row of another organization than the context is left to the policy (42501)
  IF NEW.org_id IS DISTINCT FROM NULLIF(current_setting('app.org_id', true), '')::uuid THEN
    RETURN NEW;
  END IF;
  IF NOT ((NEW.subject_kind = 'asset' AND EXISTS (SELECT 1 FROM app.asset a WHERE a.org_id = NEW.org_id AND a.id = NEW.subject_id))
       OR (NEW.subject_kind = 'location_node' AND EXISTS (SELECT 1 FROM app.location_node n WHERE n.org_id = NEW.org_id AND n.id = NEW.subject_id))) THEN
    RAISE EXCEPTION 'attribute value %: the subject % % does not exist', NEW.id, NEW.subject_kind, NEW.subject_id USING ERRCODE = '23503', CONSTRAINT = 'ck_attribute_value_history_subject';
  END IF;
  IF NEW.edit_kind = 'correction' THEN
    SELECT h.effective_from INTO target_from FROM app.attribute_value_history h
      WHERE h.org_id = NEW.org_id AND h.id = NEW.supersedes_id AND h.subject_kind = NEW.subject_kind AND h.subject_id = NEW.subject_id AND h.attribute_code = NEW.attribute_code;
    IF NOT FOUND OR target_from <> NEW.effective_from THEN
      RAISE EXCEPTION 'attribute value %: a correction keeps the subject, attribute and effective date of the row it corrects', NEW.id
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_attribute_value_history_correction';
    END IF;
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_attribute_value_history_guard BEFORE INSERT OR UPDATE ON app.attribute_value_history FOR EACH ROW EXECUTE FUNCTION app.tg_attribute_value_history_guard();

-- ---------------------------------------------------------------- 3. site time zone edit kinds
ALTER TABLE app.site_timezone_history ADD COLUMN edit_kind text NOT NULL DEFAULT 'changed'
  CONSTRAINT ck_site_timezone_history_edit_kind CHECK (edit_kind IN ('changed','correction'));
ALTER TABLE app.site_timezone_history ADD CONSTRAINT ck_site_timezone_history_correction_reason CHECK (edit_kind <> 'correction' OR char_length(btrim(reason)) >= 10);
-- one changed row per site and instant; a correction carries the instant of the row it corrects
ALTER TABLE app.site_timezone_history DROP CONSTRAINT uq_site_timezone_history_from;
CREATE UNIQUE INDEX uq_site_timezone_history_from ON app.site_timezone_history (org_id, site_id, effective_from) WHERE edit_kind = 'changed';

-- ---------------------------------------------------------------- 4. calculation run input sources
ALTER TABLE app.calc_run ADD COLUMN input_sources jsonb
  CONSTRAINT ck_calc_run_input_sources CHECK (input_sources IS NULL OR jsonb_typeof(input_sources) = 'object');
CREATE INDEX ix_calc_run_input_sources ON app.calc_run USING gin (input_sources jsonb_path_ops) WHERE input_sources IS NOT NULL;
