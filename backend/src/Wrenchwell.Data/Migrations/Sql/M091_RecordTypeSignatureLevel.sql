-- M091 (Run 9 round R2, part C: PEN-14 signature level per record type, effective-dated; Functional Spec Pack enablement R2 sections 2.3,
-- 3.2, 8; Addendum D8, D35; fork K514). Additive only: M001-M090 are not edited.
-- app.record_type_signature_level: the level (simple or part11) of a record type for an organization from a date. A stricter level is in
-- force at once (approved by the saver); a lower one is stored proposed until a different administrator approves it. The level of a
-- signature is the latest approved row with effective_from on or before the signing date (site-local). One row per type and date.
-- The only allowed UPDATE: approved_by and approved_at from null to set (WW001 otherwise).
-- Locks: one new, empty table.

CREATE TABLE app.record_type_signature_level (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  record_type_id uuid NOT NULL,
  level text CHECK (level IN ('simple','part11')) NOT NULL,
  effective_from date NOT NULL,
  reason text CHECK (reason IS NULL OR char_length(btrim(reason)) BETWEEN 1 AND 1000),
  proposed_by uuid NOT NULL,
  proposed_at timestamptz NOT NULL,
  approved_by uuid,
  approved_at timestamptz,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.record_type_signature_level ADD CONSTRAINT pk_record_type_signature_level PRIMARY KEY (org_id, id);
ALTER TABLE app.record_type_signature_level ADD CONSTRAINT uq_record_type_signature_level_date UNIQUE (org_id, record_type_id, effective_from);
ALTER TABLE app.record_type_signature_level ADD CONSTRAINT ck_record_type_signature_level_approval CHECK ((approved_by IS NULL) = (approved_at IS NULL));
ALTER TABLE app.record_type_signature_level ADD CONSTRAINT fk_record_type_signature_level_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.record_type_signature_level ADD CONSTRAINT fk_record_type_signature_level_record_type_id FOREIGN KEY (record_type_id) REFERENCES rules.record_type (id);
ALTER TABLE app.record_type_signature_level ADD CONSTRAINT fk_record_type_signature_level_proposed_by FOREIGN KEY (org_id, proposed_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.record_type_signature_level ADD CONSTRAINT fk_record_type_signature_level_approved_by FOREIGN KEY (org_id, approved_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_record_type_signature_level_record_type_id ON app.record_type_signature_level (record_type_id);
CREATE INDEX ix_record_type_signature_level_proposed_by ON app.record_type_signature_level (org_id, proposed_by);
CREATE INDEX ix_record_type_signature_level_approved_by ON app.record_type_signature_level (org_id, approved_by) WHERE approved_by IS NOT NULL;
ALTER TABLE app.record_type_signature_level ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.record_type_signature_level FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.record_type_signature_level AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.record_type_signature_level FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.record_type_signature_level TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.record_type_signature_level FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.record_type_signature_level FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.record_type_signature_level FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.record_type_signature_level FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'record_type_id', 'level', 'effective_from', 'reason', 'proposed_by', 'proposed_at', 'created_at', 'created_by');
-- the one allowed change: the approval of a proposed row (an approved row never changes again)
CREATE FUNCTION app.tg_record_type_signature_level_approval() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.approved_at IS NOT NULL OR NEW.approved_at IS NULL OR NEW.approved_by IS NULL THEN
    RAISE EXCEPTION 'signature level % is approved and cannot change', OLD.id USING ERRCODE = 'WW001', CONSTRAINT = 'ck_record_type_signature_level_final';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_record_type_signature_level_approval BEFORE UPDATE ON app.record_type_signature_level FOR EACH ROW EXECUTE FUNCTION app.tg_record_type_signature_level_approval();
