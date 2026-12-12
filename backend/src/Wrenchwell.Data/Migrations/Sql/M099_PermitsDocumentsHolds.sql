-- M099 (Run 9 round R5: PEN-34 to PEN-38, AM-06, AM-07, AM-08, PEN-31-AC8/AC9, AM-15-AC2; Functional Spec Pack enablement R5, as ruled by
-- Addendum D15, D16, D17 and forks K532 to K537, K545, K658; ALL R5 schema in this one migration). M001-M098 are frozen. Changes to existing
-- tables are additive, or relaxing as disclosed:
--   K532 (pending permits): app.work_order_permit issued_at and expires_at DROP NOT NULL, the status CHECK gains 'pending', the validity CHECK is
--        rewritten to "both times, later expiry" unless pending (and a cancelled pending permit), the terminal trigger function is re-created so a
--        pending permit may become current or cancelled (expired and cancelled stay final, WW001).
--   D15 (permits without a work order): app.work_order_permit.work_order_id DROP NOT NULL; a permit then names its subject (asset or location
--        node, exactly one of work order and subject, ck_work_order_permit_one_subject).
--   CHECK widenings, restating every earlier value: app.reminder_log.item_type (work_order_permit, controlled_document; the list of M097 kept),
--        app.document.owner_kind (register) with ck_document_one_owner, app.asset.status and app.asset_status_event statuses (mothballed),
--        app.certification.subject_type (hold), app.record_signature subject kinds (work_order_permit).
-- New tables (org-owned conventions: composite key, UUIDv7 id, FORCE RLS ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no DELETE grant,
-- tg_bump_row_version, tg_reject_delete, tg_reject_truncate): permit_template_version, permit_link, document_link, document_pin,
-- controlled_document, hold, hold_acknowledgment. Polymorphic keys (hold.target_id, document_link.target_id, work_order_permit.subject_id)
-- are checked against the organization's own rows by a BEFORE trigger (23503), leaving another organization's row to the policy (42501).
-- No extension (A3). Locks: ADD COLUMN without defaults or with constant defaults (catalog only); CHECK swaps are added NOT VALID and validated
-- after (a short ACCESS EXCLUSIVE lock); the legacy document_revision backfill updates every revision row once, BEFORE the freeze trigger exists.

-- ================================================================ 1. app.permit_template_version (D15, PEN-34-AC3)
CREATE TABLE app.permit_template_version (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  permit_template_id uuid NOT NULL,
  version_no integer CHECK (version_no >= 1) NOT NULL,
  state text DEFAULT 'draft' CHECK (state IN ('draft','published','retired')) NOT NULL,
  fields_schema jsonb DEFAULT '[]'::jsonb CHECK (jsonb_typeof(fields_schema) = 'array' AND jsonb_array_length(fields_schema) <= 50) NOT NULL,
  signer_slots jsonb DEFAULT '[]'::jsonb CHECK (jsonb_typeof(signer_slots) = 'array' AND jsonb_array_length(signer_slots) <= 10) NOT NULL,
  max_duration_minutes integer CHECK (max_duration_minutes BETWEEN 1 AND 527040) NOT NULL,
  min_wait_minutes integer CHECK (min_wait_minutes IS NULL OR min_wait_minutes BETWEEN 1 AND 527040),
  early_close text CHECK (early_close IS NULL OR early_close IN ('block','reason')),
  cancel_requires_signature boolean DEFAULT false NOT NULL,
  reminder_lead_minutes integer[] DEFAULT '{}'::integer[] CHECK (cardinality(reminder_lead_minutes) <= 10 AND 0 < ALL (reminder_lead_minutes)) NOT NULL,
  retention_months integer CHECK (retention_months IS NULL OR retention_months BETWEEN 1 AND 1200),
  hard_stop boolean,
  published_at timestamptz,
  published_by uuid,
  retired_at timestamptz,
  retired_by uuid,
  retire_reason text CHECK (retire_reason IS NULL OR char_length(btrim(retire_reason)) BETWEEN 1 AND 1000),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.permit_template_version ADD CONSTRAINT pk_permit_template_version PRIMARY KEY (org_id, id);
ALTER TABLE app.permit_template_version ADD CONSTRAINT uq_permit_template_version_no UNIQUE (org_id, permit_template_id, version_no);
-- a minimum wait names what an early close does, and the reverse
ALTER TABLE app.permit_template_version ADD CONSTRAINT ck_permit_template_version_min_wait CHECK ((min_wait_minutes IS NULL) = (early_close IS NULL));
ALTER TABLE app.permit_template_version ADD CONSTRAINT ck_permit_template_version_min_wait_max CHECK (min_wait_minutes IS NULL OR min_wait_minutes <= max_duration_minutes);
ALTER TABLE app.permit_template_version ADD CONSTRAINT fk_permit_template_version_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.permit_template_version ADD CONSTRAINT fk_permit_template_version_permit_template_id FOREIGN KEY (org_id, permit_template_id) REFERENCES app.permit_template (org_id, id);
ALTER TABLE app.permit_template_version ADD CONSTRAINT fk_permit_template_version_published_by FOREIGN KEY (org_id, published_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.permit_template_version ADD CONSTRAINT fk_permit_template_version_retired_by FOREIGN KEY (org_id, retired_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_permit_template_version_published_by ON app.permit_template_version (org_id, published_by) WHERE published_by IS NOT NULL;
CREATE INDEX ix_permit_template_version_retired_by ON app.permit_template_version (org_id, retired_by) WHERE retired_by IS NOT NULL;
ALTER TABLE app.permit_template_version ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.permit_template_version FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.permit_template_version AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.permit_template_version FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.permit_template_version TO ww_app;
-- PEN-34-AC3: a published version never changes its content; published -> retired is the only later move; a draft is editable
CREATE FUNCTION app.tg_permit_template_version_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE keep text[] := ARRAY['state','retired_at','retired_by','retire_reason','updated_at','updated_by','row_version'];
BEGIN
  IF NEW.permit_template_id IS DISTINCT FROM OLD.permit_template_id OR NEW.version_no IS DISTINCT FROM OLD.version_no THEN
    RAISE EXCEPTION 'permit template version %: the template and number never change', OLD.id USING ERRCODE = 'WW001', CONSTRAINT = 'tg_permit_template_version_frozen';
  END IF;
  IF OLD.state = 'draft' THEN
    RETURN NEW;
  END IF;
  IF (to_jsonb(NEW) - keep) IS DISTINCT FROM (to_jsonb(OLD) - keep) THEN
    RAISE EXCEPTION 'permit template version % is % and its content is frozen', OLD.id, OLD.state USING ERRCODE = 'WW001', CONSTRAINT = 'tg_permit_template_version_frozen';
  END IF;
  IF (OLD.state = 'retired' AND NEW.state <> 'retired') OR (OLD.state = 'published' AND NEW.state NOT IN ('published','retired')) THEN
    RAISE EXCEPTION 'permit template version %: % cannot become %', OLD.id, OLD.state, NEW.state USING ERRCODE = 'WW001', CONSTRAINT = 'tg_permit_template_version_frozen';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_permit_template_version_frozen BEFORE UPDATE ON app.permit_template_version FOR EACH ROW EXECUTE FUNCTION app.tg_permit_template_version_frozen();
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.permit_template_version FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.permit_template_version FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.permit_template_version FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.permit_template_version FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('permit_template_id', 'version_no', 'created_at', 'created_by');

-- ================================================================ 2. app.work_order_permit (D15, K532, K533, K545)
ALTER TABLE app.work_order_permit ADD COLUMN permit_template_version_id uuid;
ALTER TABLE app.work_order_permit ADD COLUMN field_values jsonb CONSTRAINT ck_work_order_permit_field_values CHECK (field_values IS NULL OR jsonb_typeof(field_values) = 'object');
ALTER TABLE app.work_order_permit ADD COLUMN subject_kind text CONSTRAINT ck_work_order_permit_subject_kind CHECK (subject_kind IS NULL OR subject_kind IN ('asset','location_node'));
ALTER TABLE app.work_order_permit ADD COLUMN subject_id uuid;
ALTER TABLE app.work_order_permit ADD COLUMN site_id uuid;
ALTER TABLE app.work_order_permit ALTER COLUMN work_order_id DROP NOT NULL;
ALTER TABLE app.work_order_permit ALTER COLUMN issued_at DROP NOT NULL;
ALTER TABLE app.work_order_permit ALTER COLUMN expires_at DROP NOT NULL;
-- D15: a permit belongs to a work order or names its subject (exactly one); the subject names its kind
ALTER TABLE app.work_order_permit ADD CONSTRAINT ck_work_order_permit_one_subject CHECK (
  ((work_order_id IS NOT NULL) <> (subject_id IS NOT NULL)) AND ((subject_kind IS NULL) = (subject_id IS NULL)));
-- K532: pending is added (the earlier three kept)
ALTER TABLE app.work_order_permit DROP CONSTRAINT work_order_permit_status_check;
ALTER TABLE app.work_order_permit ADD CONSTRAINT work_order_permit_status_check CHECK (status IN ('pending','current','expired','cancelled')) NOT VALID;
ALTER TABLE app.work_order_permit VALIDATE CONSTRAINT work_order_permit_status_check;
-- K532: the times come together; a pending permit has none; a current or expired one has both with a later expiry (a pending permit may be
-- cancelled before it was ever issued)
ALTER TABLE app.work_order_permit DROP CONSTRAINT ck_work_order_permit_validity;
ALTER TABLE app.work_order_permit ADD CONSTRAINT ck_work_order_permit_validity CHECK (
  ((issued_at IS NULL) = (expires_at IS NULL)) AND (issued_at IS NULL OR expires_at > issued_at)
  AND (status <> 'pending' OR issued_at IS NULL) AND (status NOT IN ('current','expired') OR issued_at IS NOT NULL)) NOT VALID;
ALTER TABLE app.work_order_permit VALIDATE CONSTRAINT ck_work_order_permit_validity;
ALTER TABLE app.work_order_permit ADD CONSTRAINT fk_work_order_permit_permit_template_version_id FOREIGN KEY (org_id, permit_template_version_id) REFERENCES app.permit_template_version (org_id, id);
ALTER TABLE app.work_order_permit ADD CONSTRAINT fk_work_order_permit_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
CREATE INDEX ix_work_order_permit_permit_template_version_id ON app.work_order_permit (org_id, permit_template_version_id) WHERE permit_template_version_id IS NOT NULL;
CREATE INDEX ix_work_order_permit_subject ON app.work_order_permit (org_id, subject_kind, subject_id) WHERE subject_id IS NOT NULL;
CREATE INDEX ix_work_order_permit_site_id ON app.work_order_permit (org_id, site_id) WHERE site_id IS NOT NULL;
-- K532: pending may become current or cancelled; a permit moves on only from pending or current; expired and cancelled never change (WW001)
CREATE OR REPLACE FUNCTION app.tg_work_order_permit_terminal() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.status NOT IN ('pending','current') THEN
    RAISE EXCEPTION 'work order permit % is % and cannot change', OLD.id, OLD.status USING ERRCODE = 'WW001';
  END IF;
  IF OLD.status = 'current' AND NEW.status = 'pending' THEN
    RAISE EXCEPTION 'work order permit % is current and cannot become pending', OLD.id USING ERRCODE = 'WW001';
  END IF;
  IF OLD.status = 'pending' AND NEW.status = 'expired' THEN
    RAISE EXCEPTION 'work order permit % is pending and cannot expire', OLD.id USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
-- RS isolation (polymorphic subject): the subject is an asset or a location node of the permit's own organization (23503); a row of another
-- organization than the context is left to the policy (42501)
CREATE FUNCTION app.tg_work_order_permit_subject_org() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.subject_id IS NULL OR NEW.org_id IS DISTINCT FROM NULLIF(current_setting('app.org_id', true), '')::uuid THEN
    RETURN NEW;
  END IF;
  IF (NEW.subject_kind = 'asset' AND NOT EXISTS (SELECT 1 FROM app.asset a WHERE a.org_id = NEW.org_id AND a.id = NEW.subject_id))
     OR (NEW.subject_kind = 'location_node' AND NOT EXISTS (SELECT 1 FROM app.location_node n WHERE n.org_id = NEW.org_id AND n.id = NEW.subject_id)) THEN
    RAISE EXCEPTION 'work order permit %: subject % is not a % of the organization', NEW.id, NEW.subject_id, NEW.subject_kind USING ERRCODE = '23503', CONSTRAINT = 'ck_work_order_permit_subject_org';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_b_work_order_permit_subject_org BEFORE INSERT OR UPDATE OF subject_id, subject_kind ON app.work_order_permit
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_permit_subject_org();

-- ================================================================ 3. app.permit_link (D15: a permit counted for another work order or permit)
CREATE TABLE app.permit_link (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  permit_id uuid NOT NULL,
  target_kind text CHECK (target_kind IN ('work_order','permit')) NOT NULL,
  target_work_order_id uuid,
  target_permit_id uuid,
  link_kind text DEFAULT 'covers' CHECK (link_kind ~ '^[a-z][a-z0-9_]{0,39}$') NOT NULL,
  ended_at timestamptz,
  ended_by uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.permit_link ADD CONSTRAINT pk_permit_link PRIMARY KEY (org_id, id);
ALTER TABLE app.permit_link ADD CONSTRAINT ck_permit_link_target CHECK (
  (target_kind = 'work_order' AND target_work_order_id IS NOT NULL AND target_permit_id IS NULL)
  OR (target_kind = 'permit' AND target_permit_id IS NOT NULL AND target_work_order_id IS NULL));
ALTER TABLE app.permit_link ADD CONSTRAINT ck_permit_link_not_self CHECK (target_permit_id IS DISTINCT FROM permit_id);
ALTER TABLE app.permit_link ADD CONSTRAINT ck_permit_link_ended CHECK ((ended_at IS NULL) = (ended_by IS NULL));
ALTER TABLE app.permit_link ADD CONSTRAINT fk_permit_link_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.permit_link ADD CONSTRAINT fk_permit_link_permit_id FOREIGN KEY (org_id, permit_id) REFERENCES app.work_order_permit (org_id, id);
ALTER TABLE app.permit_link ADD CONSTRAINT fk_permit_link_target_work_order_id FOREIGN KEY (org_id, target_work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.permit_link ADD CONSTRAINT fk_permit_link_target_permit_id FOREIGN KEY (org_id, target_permit_id) REFERENCES app.work_order_permit (org_id, id);
ALTER TABLE app.permit_link ADD CONSTRAINT fk_permit_link_ended_by FOREIGN KEY (org_id, ended_by) REFERENCES app.app_user (org_id, id);
-- one open link of a permit to a target
CREATE UNIQUE INDEX uq_permit_link_open ON app.permit_link (org_id, permit_id, target_kind, coalesce(target_work_order_id, target_permit_id)) WHERE ended_at IS NULL;
CREATE INDEX ix_permit_link_permit_id ON app.permit_link (org_id, permit_id);
CREATE INDEX ix_permit_link_target_work_order_id ON app.permit_link (org_id, target_work_order_id) WHERE target_work_order_id IS NOT NULL;
CREATE INDEX ix_permit_link_target_permit_id ON app.permit_link (org_id, target_permit_id) WHERE target_permit_id IS NOT NULL;
CREATE INDEX ix_permit_link_ended_by ON app.permit_link (org_id, ended_by) WHERE ended_by IS NOT NULL;
ALTER TABLE app.permit_link ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.permit_link FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.permit_link AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.permit_link FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.permit_link TO ww_app;
CREATE TRIGGER tg_b_permit_link_write_once BEFORE UPDATE ON app.permit_link FOR EACH ROW EXECUTE FUNCTION app.tg_r3_write_once('ended_at', 'ended_by');
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.permit_link FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.permit_link FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.permit_link FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.permit_link FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'permit_id', 'target_kind', 'target_work_order_id', 'target_permit_id', 'link_kind', 'created_at', 'created_by');

-- ================================================================ 4. app.record_signature: a permit slot signature (PEN-34-AC5, R3 signing path)
ALTER TABLE app.record_signature ADD COLUMN work_order_permit_id uuid;
ALTER TABLE app.record_signature DROP CONSTRAINT ck_record_signature_subject_kind;
ALTER TABLE app.record_signature ADD CONSTRAINT ck_record_signature_subject_kind CHECK (subject_kind IN ('pack_record','certification','work_order_permit')) NOT VALID;
ALTER TABLE app.record_signature VALIDATE CONSTRAINT ck_record_signature_subject_kind;
ALTER TABLE app.record_signature DROP CONSTRAINT ck_record_signature_subject;
ALTER TABLE app.record_signature ADD CONSTRAINT ck_record_signature_subject CHECK (
  (subject_kind = 'pack_record' AND pack_record_id IS NOT NULL AND certification_id IS NULL AND work_order_permit_id IS NULL)
  OR (subject_kind = 'certification' AND certification_id IS NOT NULL AND pack_record_id IS NULL AND work_order_permit_id IS NULL)
  OR (subject_kind = 'work_order_permit' AND work_order_permit_id IS NOT NULL AND slot_no IS NOT NULL AND pack_record_id IS NULL AND certification_id IS NULL)) NOT VALID;
ALTER TABLE app.record_signature VALIDATE CONSTRAINT ck_record_signature_subject;
ALTER TABLE app.record_signature ADD CONSTRAINT fk_record_signature_work_order_permit_id FOREIGN KEY (org_id, work_order_permit_id) REFERENCES app.work_order_permit (org_id, id);
-- PEN-34-AC5: one signature per slot of a permit (two concurrent signers of one slot: one wins, the other 23505 -> 409)
CREATE UNIQUE INDEX ux_record_signature_permit_slot ON app.record_signature (org_id, work_order_permit_id, slot_no) WHERE work_order_permit_id IS NOT NULL;

-- ================================================================ 5. app.reminder_log item types (D16, PEN-34-AC4, PEN-36-AC2; the full list restated)
ALTER TABLE app.reminder_log DROP CONSTRAINT reminder_log_item_type_check;
ALTER TABLE app.reminder_log ADD CONSTRAINT reminder_log_item_type_check CHECK (
  item_type IN ('pm_instance','pm_cycle','clock','inspection','vendor_insurance_certificate','stock_lot','calibration_record','clock_hours_warning','clock_escalation','qualification',
                'work_order_permit','controlled_document')) NOT VALID;
ALTER TABLE app.reminder_log VALIDATE CONSTRAINT reminder_log_item_type_check;

-- ================================================================ 6. app.document and app.document_revision (D16, PEN-35, PEN-36, AM-08)
ALTER TABLE app.document ADD COLUMN approval_required boolean NOT NULL DEFAULT false;
ALTER TABLE app.document DROP CONSTRAINT document_owner_kind_check;
ALTER TABLE app.document ADD CONSTRAINT document_owner_kind_check CHECK (owner_kind IN ('asset','asset_class','register')) NOT VALID;
ALTER TABLE app.document VALIDATE CONSTRAINT document_owner_kind_check;
ALTER TABLE app.document DROP CONSTRAINT ck_document_one_owner;
ALTER TABLE app.document ADD CONSTRAINT ck_document_one_owner CHECK (
  (owner_kind = 'asset' AND asset_id IS NOT NULL AND asset_class_id IS NULL)
  OR (owner_kind = 'asset_class' AND asset_class_id IS NOT NULL AND asset_id IS NULL)
  OR (owner_kind = 'register' AND asset_id IS NULL AND asset_class_id IS NULL)) NOT VALID;
ALTER TABLE app.document VALIDATE CONSTRAINT ck_document_one_owner;
ALTER TABLE app.document_revision ADD COLUMN state text;
ALTER TABLE app.document_revision ADD COLUMN approved_by uuid;
ALTER TABLE app.document_revision ADD COLUMN approved_at timestamptz;
-- PEN-35-AC8 legacy backfill (BEFORE the freeze trigger): a replaced revision is superseded, the others approved; no approver is invented
UPDATE app.document_revision SET state = CASE WHEN superseded_at IS NOT NULL THEN 'superseded' ELSE 'approved' END WHERE state IS NULL;
ALTER TABLE app.document_revision ALTER COLUMN state SET DEFAULT 'approved';
ALTER TABLE app.document_revision ALTER COLUMN state SET NOT NULL;
ALTER TABLE app.document_revision ADD CONSTRAINT ck_document_revision_state CHECK (state IN ('draft','approved','superseded'));
ALTER TABLE app.document_revision ADD CONSTRAINT ck_document_revision_superseded CHECK ((state = 'superseded') = (superseded_at IS NOT NULL));
ALTER TABLE app.document_revision ADD CONSTRAINT ck_document_revision_approval CHECK ((approved_by IS NULL) = (approved_at IS NULL) AND (state <> 'draft' OR approved_by IS NULL));
ALTER TABLE app.document_revision ADD CONSTRAINT fk_document_revision_approved_by FOREIGN KEY (org_id, approved_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_document_revision_approved_by ON app.document_revision (org_id, approved_by) WHERE approved_by IS NOT NULL;
-- PEN-35-AC2 (database floor): a revision's content never changes; an approved revision keeps its approver and moves only to superseded; a
-- superseded revision never changes; a draft becomes approved (with its approver) or superseded. A correction is a new revision.
CREATE FUNCTION app.tg_document_revision_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE keep text[] := ARRAY['state','superseded_at','approved_by','approved_at','updated_at','updated_by','row_version'];
BEGIN
  IF (to_jsonb(NEW) - keep) IS DISTINCT FROM (to_jsonb(OLD) - keep) THEN
    RAISE EXCEPTION 'document revision %: the content of a revision is frozen (a correction is a new revision)', OLD.id USING ERRCODE = 'WW001', CONSTRAINT = 'tg_document_revision_frozen';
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
CREATE TRIGGER tg_document_revision_frozen BEFORE UPDATE ON app.document_revision FOR EACH ROW EXECUTE FUNCTION app.tg_document_revision_frozen();

-- ================================================================ 7. app.document_link (D16, PEN-35-AC4: one document on many assets and locations)
CREATE TABLE app.document_link (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  document_id uuid NOT NULL,
  target_kind text CHECK (target_kind IN ('asset','location_node','asset_class')) NOT NULL,
  target_id uuid NOT NULL,
  ended_at timestamptz,
  ended_by uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.document_link ADD CONSTRAINT pk_document_link PRIMARY KEY (org_id, id);
ALTER TABLE app.document_link ADD CONSTRAINT ck_document_link_ended CHECK (ended_by IS NULL OR ended_at IS NOT NULL);
ALTER TABLE app.document_link ADD CONSTRAINT fk_document_link_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.document_link ADD CONSTRAINT fk_document_link_document_id FOREIGN KEY (org_id, document_id) REFERENCES app.document (org_id, id);
ALTER TABLE app.document_link ADD CONSTRAINT fk_document_link_ended_by FOREIGN KEY (org_id, ended_by) REFERENCES app.app_user (org_id, id);
CREATE UNIQUE INDEX uq_document_link_open ON app.document_link (org_id, document_id, target_kind, target_id) WHERE ended_at IS NULL;
CREATE INDEX ix_document_link_document_id ON app.document_link (org_id, document_id);
CREATE INDEX ix_document_link_target ON app.document_link (org_id, target_kind, target_id) WHERE ended_at IS NULL;
CREATE INDEX ix_document_link_ended_by ON app.document_link (org_id, ended_by) WHERE ended_by IS NOT NULL;
ALTER TABLE app.document_link ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.document_link FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.document_link AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.document_link FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.document_link TO ww_app;
-- RS isolation (polymorphic target): the target is a row of the link's own organization (23503); another organization's row: the policy
CREATE FUNCTION app.tg_document_link_target_org() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.org_id IS DISTINCT FROM NULLIF(current_setting('app.org_id', true), '')::uuid THEN
    RETURN NEW;
  END IF;
  IF (NEW.target_kind = 'asset' AND NOT EXISTS (SELECT 1 FROM app.asset a WHERE a.org_id = NEW.org_id AND a.id = NEW.target_id))
     OR (NEW.target_kind = 'location_node' AND NOT EXISTS (SELECT 1 FROM app.location_node n WHERE n.org_id = NEW.org_id AND n.id = NEW.target_id))
     OR (NEW.target_kind = 'asset_class' AND NOT EXISTS (SELECT 1 FROM app.asset_class c WHERE c.org_id = NEW.org_id AND c.id = NEW.target_id)) THEN
    RAISE EXCEPTION 'document link %: target % is not a % of the organization', NEW.id, NEW.target_id, NEW.target_kind USING ERRCODE = '23503', CONSTRAINT = 'ck_document_link_target_org';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_document_link_target_org BEFORE INSERT OR UPDATE OF target_id, target_kind ON app.document_link FOR EACH ROW EXECUTE FUNCTION app.tg_document_link_target_org();
CREATE TRIGGER tg_b_document_link_write_once BEFORE UPDATE ON app.document_link FOR EACH ROW EXECUTE FUNCTION app.tg_r3_write_once('ended_at', 'ended_by');
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.document_link FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.document_link FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.document_link FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.document_link FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('document_id', 'target_kind', 'target_id', 'created_at', 'created_by');

-- ================================================================ 8. app.document_pin (D16, PEN-35-AC1: a work order pins a revision)
CREATE TABLE app.document_pin (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  work_order_id uuid NOT NULL,
  document_id uuid NOT NULL,
  document_revision_id uuid NOT NULL,
  revision_no integer CHECK (revision_no >= 1) NOT NULL,
  released_at timestamptz,
  released_by uuid,
  released_reason text CHECK (released_reason IS NULL OR char_length(btrim(released_reason)) BETWEEN 1 AND 500),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.document_pin ADD CONSTRAINT pk_document_pin PRIMARY KEY (org_id, id);
ALTER TABLE app.document_pin ADD CONSTRAINT ck_document_pin_released CHECK ((released_at IS NULL) = (released_by IS NULL) AND (released_at IS NULL) = (released_reason IS NULL));
ALTER TABLE app.document_pin ADD CONSTRAINT fk_document_pin_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.document_pin ADD CONSTRAINT fk_document_pin_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.document_pin ADD CONSTRAINT fk_document_pin_document_id FOREIGN KEY (org_id, document_id) REFERENCES app.document (org_id, id);
ALTER TABLE app.document_pin ADD CONSTRAINT fk_document_pin_document_revision_id FOREIGN KEY (org_id, document_revision_id) REFERENCES app.document_revision (org_id, id);
ALTER TABLE app.document_pin ADD CONSTRAINT fk_document_pin_released_by FOREIGN KEY (org_id, released_by) REFERENCES app.app_user (org_id, id);
-- one live pin of a document per work order
CREATE UNIQUE INDEX uq_document_pin_live ON app.document_pin (org_id, work_order_id, document_id) WHERE released_at IS NULL;
CREATE INDEX ix_document_pin_work_order_id ON app.document_pin (org_id, work_order_id);
CREATE INDEX ix_document_pin_document_id ON app.document_pin (org_id, document_id);
CREATE INDEX ix_document_pin_document_revision_id ON app.document_pin (org_id, document_revision_id);
CREATE INDEX ix_document_pin_released_by ON app.document_pin (org_id, released_by) WHERE released_by IS NOT NULL;
ALTER TABLE app.document_pin ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.document_pin FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.document_pin AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.document_pin FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.document_pin TO ww_app;
CREATE TRIGGER tg_b_document_pin_write_once BEFORE UPDATE ON app.document_pin FOR EACH ROW EXECUTE FUNCTION app.tg_r3_write_once('released_at', 'released_by', 'released_reason');
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.document_pin FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.document_pin FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.document_pin FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.document_pin FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'work_order_id', 'document_id', 'document_revision_id', 'revision_no', 'created_at', 'created_by');
CREATE TRIGGER tg_work_order_child_sealed BEFORE INSERT OR UPDATE ON app.document_pin FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_child_sealed();

-- ================================================================ 9. app.controlled_document (D16, PEN-36: the register of non-asset documents)
CREATE TABLE app.controlled_document (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  document_id uuid NOT NULL,
  document_type_value_id uuid NOT NULL,
  site_id uuid,
  owner_user_id uuid NOT NULL,
  review_interval_months integer CHECK (review_interval_months BETWEEN 1 AND 120) NOT NULL,
  review_due_on date NOT NULL,
  last_reviewed_on date,
  last_reviewed_by uuid,
  status text DEFAULT 'active' CHECK (status IN ('active','retired')) NOT NULL,
  retired_at timestamptz,
  retired_by uuid,
  retire_reason text CHECK (retire_reason IS NULL OR char_length(btrim(retire_reason)) BETWEEN 1 AND 1000),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.controlled_document ADD CONSTRAINT pk_controlled_document PRIMARY KEY (org_id, id);
ALTER TABLE app.controlled_document ADD CONSTRAINT uq_controlled_document_document UNIQUE (org_id, document_id);
ALTER TABLE app.controlled_document ADD CONSTRAINT ck_controlled_document_retired CHECK ((status = 'retired') = (retired_at IS NOT NULL) AND (retired_at IS NULL) = (retired_by IS NULL) AND (retired_at IS NULL) = (retire_reason IS NULL));
ALTER TABLE app.controlled_document ADD CONSTRAINT ck_controlled_document_reviewed CHECK ((last_reviewed_on IS NULL) = (last_reviewed_by IS NULL));
ALTER TABLE app.controlled_document ADD CONSTRAINT fk_controlled_document_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.controlled_document ADD CONSTRAINT fk_controlled_document_document_id FOREIGN KEY (org_id, document_id) REFERENCES app.document (org_id, id);
ALTER TABLE app.controlled_document ADD CONSTRAINT fk_controlled_document_document_type_value_id FOREIGN KEY (org_id, document_type_value_id) REFERENCES app.config_list_value (org_id, id);
ALTER TABLE app.controlled_document ADD CONSTRAINT fk_controlled_document_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.controlled_document ADD CONSTRAINT fk_controlled_document_owner_user_id FOREIGN KEY (org_id, owner_user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.controlled_document ADD CONSTRAINT fk_controlled_document_last_reviewed_by FOREIGN KEY (org_id, last_reviewed_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.controlled_document ADD CONSTRAINT fk_controlled_document_retired_by FOREIGN KEY (org_id, retired_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_controlled_document_document_type_value_id ON app.controlled_document (org_id, document_type_value_id);
CREATE INDEX ix_controlled_document_site_id ON app.controlled_document (org_id, site_id) WHERE site_id IS NOT NULL;
CREATE INDEX ix_controlled_document_owner_user_id ON app.controlled_document (org_id, owner_user_id);
CREATE INDEX ix_controlled_document_last_reviewed_by ON app.controlled_document (org_id, last_reviewed_by) WHERE last_reviewed_by IS NOT NULL;
CREATE INDEX ix_controlled_document_retired_by ON app.controlled_document (org_id, retired_by) WHERE retired_by IS NOT NULL;
-- ControlledDocumentReminderJobs: the active rows by due date
CREATE INDEX ix_controlled_document_review_due ON app.controlled_document (org_id, review_due_on) WHERE status = 'active';
ALTER TABLE app.controlled_document ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.controlled_document FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.controlled_document AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.controlled_document FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.controlled_document TO ww_app;
-- PEN-36-AC5: a retired register row never changes again
CREATE FUNCTION app.tg_controlled_document_retired() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.status = 'retired' THEN
    RAISE EXCEPTION 'controlled document % is retired and never changes', OLD.id USING ERRCODE = 'WW001', CONSTRAINT = 'tg_controlled_document_retired';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_controlled_document_retired BEFORE UPDATE ON app.controlled_document FOR EACH ROW EXECUTE FUNCTION app.tg_controlled_document_retired();
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.controlled_document FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.controlled_document FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.controlled_document FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.controlled_document FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('document_id', 'created_at', 'created_by');

-- ================================================================ 10. app.hold (D17, K535, A13, PEN-37: a light hold, never a status change)
CREATE TABLE app.hold (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  target_kind text CHECK (target_kind IN ('asset','location_node')) NOT NULL,
  target_id uuid NOT NULL,
  site_id uuid NOT NULL,
  reason_value_id uuid NOT NULL,
  reason_code text CHECK (char_length(reason_code) BETWEEN 1 AND 100) NOT NULL,
  reason_note text CHECK (reason_note IS NULL OR char_length(btrim(reason_note)) BETWEEN 1 AND 1000),
  source text DEFAULT 'manual' CHECK (source IN ('manual','inspection','work_order','request','defect_report')) NOT NULL,
  source_ref_id uuid,
  pack_code text CHECK (pack_code IS NULL OR pack_code ~ '^[a-z][a-z0-9_]{1,59}$'),
  expected_end_on date,
  counts_as_downtime boolean DEFAULT false NOT NULL,
  state text DEFAULT 'active' CHECK (state IN ('active','restored_awaiting_signoff','cleared')) NOT NULL,
  started_at timestamptz NOT NULL,
  restored_at timestamptz,
  restored_by uuid,
  cleared_at timestamptz,
  cleared_by uuid,
  clear_certification_id uuid,
  override_reason text CHECK (override_reason IS NULL OR char_length(btrim(override_reason)) BETWEEN 3 AND 1000),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.hold ADD CONSTRAINT pk_hold PRIMARY KEY (org_id, id);
ALTER TABLE app.hold ADD CONSTRAINT ck_hold_state_stamps CHECK (
  (state = 'active' AND restored_at IS NULL AND cleared_at IS NULL)
  OR (state = 'restored_awaiting_signoff' AND restored_at IS NOT NULL AND cleared_at IS NULL)
  OR (state = 'cleared' AND restored_at IS NOT NULL AND cleared_at IS NOT NULL));
ALTER TABLE app.hold ADD CONSTRAINT ck_hold_restored_by CHECK ((restored_at IS NULL) = (restored_by IS NULL) AND (cleared_at IS NULL) = (cleared_by IS NULL));
ALTER TABLE app.hold ADD CONSTRAINT ck_hold_clear_basis CHECK (clear_certification_id IS NULL OR override_reason IS NULL);
ALTER TABLE app.hold ADD CONSTRAINT fk_hold_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.hold ADD CONSTRAINT fk_hold_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.hold ADD CONSTRAINT fk_hold_reason_value_id FOREIGN KEY (org_id, reason_value_id) REFERENCES app.config_list_value (org_id, id);
ALTER TABLE app.hold ADD CONSTRAINT fk_hold_restored_by FOREIGN KEY (org_id, restored_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.hold ADD CONSTRAINT fk_hold_cleared_by FOREIGN KEY (org_id, cleared_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.hold ADD CONSTRAINT fk_hold_clear_certification_id FOREIGN KEY (org_id, clear_certification_id) REFERENCES app.certification (org_id, id);
CREATE INDEX ix_hold_target ON app.hold (org_id, target_kind, target_id) WHERE state <> 'cleared';
CREATE INDEX ix_hold_site_state ON app.hold (org_id, site_id, state);
CREATE INDEX ix_hold_reason_value_id ON app.hold (org_id, reason_value_id);
CREATE INDEX ix_hold_restored_by ON app.hold (org_id, restored_by) WHERE restored_by IS NOT NULL;
CREATE INDEX ix_hold_cleared_by ON app.hold (org_id, cleared_by) WHERE cleared_by IS NOT NULL;
CREATE INDEX ix_hold_clear_certification_id ON app.hold (org_id, clear_certification_id) WHERE clear_certification_id IS NOT NULL;
ALTER TABLE app.hold ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.hold FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.hold AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.hold FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.hold TO ww_app;
-- PEN-37-AC8: a cleared hold is frozen; the state moves forward only (active -> restored_awaiting_signoff -> cleared, or active -> cleared at a restore)
CREATE FUNCTION app.tg_hold_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.state = 'cleared' THEN
    RAISE EXCEPTION 'hold % is cleared and never changes', OLD.id USING ERRCODE = 'WW001', CONSTRAINT = 'tg_hold_frozen';
  END IF;
  IF OLD.state = 'restored_awaiting_signoff' AND NEW.state = 'active' THEN
    RAISE EXCEPTION 'hold % is restored and cannot become active again (place a new hold)', OLD.id USING ERRCODE = 'WW001', CONSTRAINT = 'tg_hold_frozen';
  END IF;
  RETURN NEW;
END $$;
-- RS isolation (polymorphic target): the target is an asset or a location node of the hold's own organization (23503); another
-- organization's row is left to the policy (42501)
CREATE FUNCTION app.tg_hold_target_org() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.org_id IS DISTINCT FROM NULLIF(current_setting('app.org_id', true), '')::uuid THEN
    RETURN NEW;
  END IF;
  IF (NEW.target_kind = 'asset' AND NOT EXISTS (SELECT 1 FROM app.asset a WHERE a.org_id = NEW.org_id AND a.id = NEW.target_id))
     OR (NEW.target_kind = 'location_node' AND NOT EXISTS (SELECT 1 FROM app.location_node n WHERE n.org_id = NEW.org_id AND n.id = NEW.target_id)) THEN
    RAISE EXCEPTION 'hold %: target % is not a % of the organization', NEW.id, NEW.target_id, NEW.target_kind USING ERRCODE = '23503', CONSTRAINT = 'ck_hold_target_org';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_hold_frozen BEFORE UPDATE ON app.hold FOR EACH ROW EXECUTE FUNCTION app.tg_hold_frozen();
CREATE TRIGGER tg_a_hold_target_org BEFORE INSERT OR UPDATE OF target_id, target_kind ON app.hold FOR EACH ROW EXECUTE FUNCTION app.tg_hold_target_org();
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.hold FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.hold FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.hold FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.hold FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'target_kind', 'target_id', 'site_id', 'reason_value_id', 'reason_code', 'source', 'source_ref_id', 'started_at', 'created_at', 'created_by');

-- ================================================================ 11. app.hold_acknowledgment (PEN-31-AC9: a person acknowledges a hold review; append-only)
CREATE TABLE app.hold_acknowledgment (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  hold_id uuid NOT NULL,
  user_id uuid NOT NULL,
  acknowledged_at timestamptz NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.hold_acknowledgment ADD CONSTRAINT pk_hold_acknowledgment PRIMARY KEY (org_id, id);
ALTER TABLE app.hold_acknowledgment ADD CONSTRAINT uq_hold_acknowledgment_person UNIQUE (org_id, hold_id, user_id);
ALTER TABLE app.hold_acknowledgment ADD CONSTRAINT fk_hold_acknowledgment_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.hold_acknowledgment ADD CONSTRAINT fk_hold_acknowledgment_hold_id FOREIGN KEY (org_id, hold_id) REFERENCES app.hold (org_id, id);
ALTER TABLE app.hold_acknowledgment ADD CONSTRAINT fk_hold_acknowledgment_user_id FOREIGN KEY (org_id, user_id) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_hold_acknowledgment_user_id ON app.hold_acknowledgment (org_id, user_id);
ALTER TABLE app.hold_acknowledgment ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.hold_acknowledgment FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.hold_acknowledgment AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.hold_acknowledgment FROM PUBLIC;
-- append-only: UPDATE is granted so a statement reaching no row answers 0 rows (RLS), and tg_reject_update refuses any row it would change
GRANT SELECT, INSERT, UPDATE ON app.hold_acknowledgment TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.hold_acknowledgment FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.hold_acknowledgment FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.hold_acknowledgment FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.hold_acknowledgment FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();

-- ================================================================ 12. app.certification subject hold (K535: the clearance of a hold)
ALTER TABLE app.certification DROP CONSTRAINT certification_subject_type_check;
ALTER TABLE app.certification ADD CONSTRAINT certification_subject_type_check CHECK (subject_type IN ('asset','pack_record','work_order','location','hold')) NOT VALID;
ALTER TABLE app.certification VALIDATE CONSTRAINT certification_subject_type_check;

-- ================================================================ 13. mothballed (PEN-38, D17, AM-15-AC2)
ALTER TABLE app.asset DROP CONSTRAINT asset_status_check;
ALTER TABLE app.asset ADD CONSTRAINT asset_status_check CHECK (status IN ('in_service','out_of_service','standby','mothballed','retired','disposed')) NOT VALID;
ALTER TABLE app.asset VALIDATE CONSTRAINT asset_status_check;
ALTER TABLE app.asset_status_event DROP CONSTRAINT asset_status_event_from_status_check;
ALTER TABLE app.asset_status_event ADD CONSTRAINT asset_status_event_from_status_check CHECK (from_status IN ('in_service','out_of_service','standby','mothballed','retired','disposed')) NOT VALID;
ALTER TABLE app.asset_status_event VALIDATE CONSTRAINT asset_status_event_from_status_check;
ALTER TABLE app.asset_status_event DROP CONSTRAINT asset_status_event_to_status_check;
ALTER TABLE app.asset_status_event ADD CONSTRAINT asset_status_event_to_status_check CHECK (to_status IN ('in_service','out_of_service','standby','mothballed','retired','disposed')) NOT VALID;
ALTER TABLE app.asset_status_event VALIDATE CONSTRAINT asset_status_event_to_status_check;
ALTER TABLE app.asset_status_event ADD COLUMN mothball_interval_days integer CONSTRAINT ck_asset_status_event_mothball_interval_days CHECK (mothball_interval_days IS NULL OR mothball_interval_days BETWEEN 1 AND 3660);
-- PEN-38-AC2: a move to mothballed stores its review interval; no other move does
ALTER TABLE app.asset_status_event ADD CONSTRAINT ck_asset_status_event_mothball_interval CHECK ((to_status = 'mothballed') = (mothball_interval_days IS NOT NULL)) NOT VALID;
ALTER TABLE app.asset_status_event VALIDATE CONSTRAINT ck_asset_status_event_mothball_interval;
