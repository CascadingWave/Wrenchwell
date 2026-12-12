-- M115 (Run 12 round R1, Pack A Safety foundation; Functional Spec Safety R1 sections 2.5, 3.4; Addendum S6, S7, S35; forks F515, F517, F518,
-- F550). Additive or relaxing only: M001-M114 and M200-M210 are not edited.
-- 1. app.record_signature gains document_revision_id (the approval signature of a document revision of a regulated kind, S6 / F515): FK to
--    app.document_revision; subject_kind widened to the four subjects (full list restated: pack_record, certification, work_order_permit,
--    document_revision); ck_record_signature_subject re-created for exactly one subject column over the four (the three earlier branches
--    unchanged apart from the new column being null). pack_record_id has been nullable since M095 (not touched). One signature per revision
--    (ux_record_signature_document_revision: two concurrent approvals, one wins, the other 23505 -> 409). record_version of a revision
--    signature = the revision's row_version at signing (F515; the revision is frozen once approved). The table stays append-only.
-- 2. app.document_revision gains minor_edit, retraining_waived_reason, retraining_waived_by, retraining_waived_at (SAF-19, SAF-21). The waiver
--    is all three of reason (10 to 500 characters, the manual retraining reason length of SAF-21), person and time, or none.
--    tg_document_revision_frozen is re-created (F518): these four columns may change only while the revision is a draft (the approval
--    UPDATE itself, whose old state is draft, may set them); everything the M099 function froze stays frozen.
-- 3. app.document gains document_kind_code (F517; a manifest document_kinds code such as energy_control_procedure; null for every existing
--    document), write-once.
-- 4. app.document_link gains link_type (manifest choice code, for example common or specific) and location_text (1 to 200), write-once
--    (SAF-17).
-- Locks: ALTER TABLE ADD COLUMN (nullable or with a constant default: catalog-only, no rewrite) on four tables; the two record_signature
-- CHECKs are re-added NOT VALID then validated (a scan under SHARE UPDATE EXCLUSIVE); CREATE OR REPLACE FUNCTION; new triggers and indexes.

-- ---------------------------------------------------------------- 1. record_signature: a document revision approval
ALTER TABLE app.record_signature ADD COLUMN document_revision_id uuid;
ALTER TABLE app.record_signature DROP CONSTRAINT ck_record_signature_subject_kind;
ALTER TABLE app.record_signature ADD CONSTRAINT ck_record_signature_subject_kind CHECK (subject_kind IN ('pack_record','certification','work_order_permit','document_revision')) NOT VALID;
ALTER TABLE app.record_signature VALIDATE CONSTRAINT ck_record_signature_subject_kind;
ALTER TABLE app.record_signature DROP CONSTRAINT ck_record_signature_subject;
ALTER TABLE app.record_signature ADD CONSTRAINT ck_record_signature_subject CHECK (
  (subject_kind = 'pack_record' AND pack_record_id IS NOT NULL AND certification_id IS NULL AND work_order_permit_id IS NULL AND document_revision_id IS NULL)
  OR (subject_kind = 'certification' AND certification_id IS NOT NULL AND pack_record_id IS NULL AND work_order_permit_id IS NULL AND document_revision_id IS NULL)
  OR (subject_kind = 'work_order_permit' AND work_order_permit_id IS NOT NULL AND slot_no IS NOT NULL AND pack_record_id IS NULL AND certification_id IS NULL AND document_revision_id IS NULL)
  OR (subject_kind = 'document_revision' AND document_revision_id IS NOT NULL AND pack_record_id IS NULL AND certification_id IS NULL AND work_order_permit_id IS NULL)) NOT VALID;
ALTER TABLE app.record_signature VALIDATE CONSTRAINT ck_record_signature_subject;
ALTER TABLE app.record_signature ADD CONSTRAINT fk_record_signature_document_revision_id FOREIGN KEY (org_id, document_revision_id) REFERENCES app.document_revision (org_id, id);
CREATE UNIQUE INDEX ux_record_signature_document_revision ON app.record_signature (org_id, document_revision_id) WHERE document_revision_id IS NOT NULL;

-- ---------------------------------------------------------------- 2. document_revision: minor edit and retraining waiver
ALTER TABLE app.document_revision ADD COLUMN minor_edit boolean NOT NULL DEFAULT false;
ALTER TABLE app.document_revision ADD COLUMN retraining_waived_reason text CONSTRAINT ck_document_revision_retraining_waived_reason CHECK (retraining_waived_reason IS NULL OR char_length(btrim(retraining_waived_reason)) BETWEEN 10 AND 500);
ALTER TABLE app.document_revision ADD COLUMN retraining_waived_by uuid;
ALTER TABLE app.document_revision ADD COLUMN retraining_waived_at timestamptz;
ALTER TABLE app.document_revision ADD CONSTRAINT ck_document_revision_retraining_waiver CHECK (
  (retraining_waived_reason IS NULL) = (retraining_waived_by IS NULL) AND (retraining_waived_reason IS NULL) = (retraining_waived_at IS NULL));
ALTER TABLE app.document_revision ADD CONSTRAINT fk_document_revision_retraining_waived_by FOREIGN KEY (org_id, retraining_waived_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_document_revision_retraining_waived_by ON app.document_revision (org_id, retraining_waived_by) WHERE retraining_waived_by IS NOT NULL;
-- F518: the M099 freeze, plus the four Run 12 columns writable only while the revision is a draft
CREATE OR REPLACE FUNCTION app.tg_document_revision_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  keep text[] := ARRAY['state','superseded_at','approved_by','approved_at','updated_at','updated_by','row_version'];
  draft_only text[] := ARRAY['minor_edit','retraining_waived_reason','retraining_waived_by','retraining_waived_at'];
BEGIN
  IF (to_jsonb(NEW) - keep - draft_only) IS DISTINCT FROM (to_jsonb(OLD) - keep - draft_only) THEN
    RAISE EXCEPTION 'document revision %: the content of a revision is frozen (a correction is a new revision)', OLD.id USING ERRCODE = 'WW001', CONSTRAINT = 'tg_document_revision_frozen';
  END IF;
  IF OLD.state <> 'draft' AND (NEW.minor_edit IS DISTINCT FROM OLD.minor_edit OR NEW.retraining_waived_reason IS DISTINCT FROM OLD.retraining_waived_reason
                               OR NEW.retraining_waived_by IS DISTINCT FROM OLD.retraining_waived_by OR NEW.retraining_waived_at IS DISTINCT FROM OLD.retraining_waived_at) THEN
    RAISE EXCEPTION 'document revision %: the minor edit mark and the retraining waiver are set only before approval', OLD.id USING ERRCODE = 'WW001', CONSTRAINT = 'tg_document_revision_frozen';
  END IF;
  IF OLD.state = 'superseded' AND (NEW.state <> 'superseded' OR NEW.superseded_at IS DISTINCT FROM OLD.superseded_at
                                   OR NEW.approved_by IS DISTINCT FROM OLD.approved_by OR NEW.approved_at IS DISTINCT FROM OLD.approved_at) THEN
    RAISE EXCEPTION 'document revision % is superseded and never changes', OLD.id USING ERRCODE = 'WW001', CONSTRAINT = 'tg_document_revision_frozen';
  END IF;
  IF OLD.state = 'approved' AND (NEW.state NOT IN ('approved','superseded') OR NEW.approved_by IS DISTINCT FROM OLD.approved_by OR NEW.approved_at IS DISTINCT FROM OLD.approved_at) THEN
    RAISE EXCEPTION 'document revision % is approved and frozen', OLD.id USING ERRCODE = 'WW001', CONSTRAINT = 'tg_document_revision_frozen';
  END IF;
  RETURN NEW;
END $$;

-- ---------------------------------------------------------------- 3. document kind
ALTER TABLE app.document ADD COLUMN document_kind_code text CONSTRAINT ck_document_document_kind_code CHECK (document_kind_code IS NULL OR document_kind_code ~ '^[a-z][a-z0-9_]{0,59}$');
CREATE INDEX ix_document_document_kind_code ON app.document (org_id, document_kind_code) WHERE document_kind_code IS NOT NULL;
CREATE TRIGGER tg_c_document_kind_write_once BEFORE UPDATE ON app.document FOR EACH ROW EXECUTE FUNCTION app.tg_r3_write_once('document_kind_code');

-- ---------------------------------------------------------------- 4. document_link type and location
ALTER TABLE app.document_link ADD COLUMN link_type text CONSTRAINT ck_document_link_link_type CHECK (link_type IS NULL OR link_type ~ '^[a-z][a-z0-9_]{0,39}$');
ALTER TABLE app.document_link ADD COLUMN location_text text CONSTRAINT ck_document_link_location_text CHECK (location_text IS NULL OR char_length(btrim(location_text)) BETWEEN 1 AND 200);
CREATE TRIGGER tg_c_document_link_type_write_once BEFORE UPDATE ON app.document_link FOR EACH ROW EXECUTE FUNCTION app.tg_r3_write_once('link_type', 'location_text');
