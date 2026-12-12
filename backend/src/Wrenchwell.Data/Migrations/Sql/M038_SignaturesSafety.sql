-- M038 (Run 3 round R4b: WOM-25, WOM-51, WOM-26, WOM-27; Functional Spec Checklists v1 sections 8 and 10; Addendum D8, D9;
-- R4b contract forks F61 and F62). Additive only; M001-M037 are not edited.
-- Three tenant-owned tables, each with composite primary key (org_id, id), UUIDv7 ids, RLS ENABLE + FORCE with
-- ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no DELETE grant, tg_bump_row_version, tg_reject_delete (WW002),
-- tg_reject_truncate and tg_immutable_keys, the common audit columns, client_time and device_id. Every foreign key carries
-- org_id, so a row only ever references rows of its own organization. Nothing is deleted.
-- 1. app.signature (spec 10, 10.1; one table for every signing use): subject_type work_order, work_order_step,
--    inspection_record, work_order_closeout or work_order_approval with subject_id (polymorphic, no foreign key on the
--    subject itself). work_order_id (NOT in the spec field list; F61 "sealed with the order" and "retention following its
--    subject") is the order every subject type belongs to: it carries the child seal and the retention follow, and for
--    subject_type work_order it equals subject_id. signer_name and meaning_label are snapshots at signing (a later change of the person's name
--    or of the list label never changes them). level simple or part11; auth_method session, credential, pin or
--    credential_and_second_factor; device_class personal or shared. D9 at the floor: a part11 signature is always
--    credential_and_second_factor (never a PIN alone); a shared-device signature never rests on the session alone.
--    record_hash is the SHA-256 (32 bytes) of the RFC 8785 canonical JSON of the subject content at signing.
--    tg_signature_frozen (WW001): the content never changes; the only change is SG2 (signed -> superseded with
--    superseded_at and supersede_reason, optionally superseded_by_event_id); a superseded signature never changes. No API
--    route supersedes: the work order service does it on WO15/WO13. Sealed with the order on INSERT only (a signature is never
--    added to a closed order; the supersede of SG2 is not blocked by the seal). One signed signature per subject, signer role
--    and signer (ux_signature_signed; several signers per record stay allowed, a double tap does not sign twice).
-- 2. app.work_order_safety_ack (spec 8; WOM-26): the technician's acknowledgement of the safety panel with occurred and
--    recorded time and a jsonb array snapshot of the items and pinned document revisions acknowledged (at most 200
--    elements). Append-only (tg_reject_update; ww_app SELECT and INSERT); sealed with the order.
-- 3. app.work_order_permit (spec 8; WOM-27): permit_template_id, permit_number, issued_at, expires_at (later than
--    issued_at), status current, expired or cancelled, entered_by; a cancel carries cancelled_at, cancelled_by and
--    cancel_reason; an expiry carries expired_at (set by PermitExpiryJobs, once). The order, template, permit number and
--    entered_by are immutable (WW003; issued_at and expires_at may be corrected while current);
--    tg_work_order_permit_terminal (WW001): an expired or cancelled permit never changes. Sealed with the order.
-- Existing tables (additive):
-- 4. app.work_order_step.signature_id and app.inspection_record.inspector_signature_id gain their foreign keys (deferred
--    to commit, so the subject row and its signature may be written in either order in one transaction). Each key carries
--    the subject's own work order and id, so a step or record only ever names a signature OF ITSELF, on its own order.
-- 5. app.session.shared_device_declared (F62; spec 10 [U] confirmed at build: the sign-in "This is a shared device" flag
--    did not exist). app.session.kind already has shared_device, but that kind is the badge sign-in session and carries the
--    badge role limit (PLT-53 AC6), so a password sign-in on a shared device keeps kind staff and sets this flag. A session
--    is a shared-device session when kind = 'shared_device' OR shared_device_declared. Default false (every existing
--    session keeps its meaning); only a staff session may declare it; immutable once issued (tg_immutable_keys re-created).
-- Rules (rule set workorders.signature), notification types (work_order_gate_override, work_order_permit_expired,
-- signature.failures) and the retention record types (signature regulated following work_order; work_order_permit
-- regulated following work_order; work_order_safety_ack following work_order) are seeded by SystemSeeder, not here.

-- ---------------------------------------------------------------- 1. signature
CREATE TABLE app.signature (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  work_order_id uuid NOT NULL,
  subject_type text CHECK (subject_type IN ('work_order','work_order_step','inspection_record','work_order_closeout','work_order_approval')) NOT NULL,
  subject_id uuid NOT NULL,
  signer_user_id uuid NOT NULL,
  signer_name text CHECK (char_length(btrim(signer_name)) BETWEEN 1 AND 200) NOT NULL,
  signer_role text CHECK (signer_role IN ('completer','verifier','inspector','approver','acknowledger')) NOT NULL,
  meaning_id uuid NOT NULL,
  meaning_label text CHECK (char_length(btrim(meaning_label)) BETWEEN 1 AND 100) NOT NULL,
  level text DEFAULT 'simple' CHECK (level IN ('simple','part11')) NOT NULL,
  auth_method text CHECK (auth_method IN ('session','credential','pin','credential_and_second_factor')) NOT NULL,
  device_class text CHECK (device_class IN ('personal','shared')) NOT NULL,
  signed_at timestamptz DEFAULT now() NOT NULL,
  occurred_at timestamptz NOT NULL,
  record_hash bytea CHECK (octet_length(record_hash) = 32) NOT NULL,
  state text DEFAULT 'signed' CHECK (state IN ('signed','superseded')) NOT NULL,
  superseded_at timestamptz,
  superseded_by_event_id uuid,
  supersede_reason text CHECK (supersede_reason IS NULL OR char_length(btrim(supersede_reason)) BETWEEN 1 AND 500),
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.signature ADD CONSTRAINT pk_signature PRIMARY KEY (org_id, id);
-- the key a subject row names its own signature by (order, subject and signature together)
ALTER TABLE app.signature ADD CONSTRAINT uq_signature_subject UNIQUE (org_id, work_order_id, subject_id, id);
-- a work order signature names the order itself
ALTER TABLE app.signature ADD CONSTRAINT ck_signature_work_order_subject CHECK (subject_type <> 'work_order' OR subject_id = work_order_id);
-- D9: part11 is password and second factor at each signing, never a PIN alone; a shared device never signs on the session alone
ALTER TABLE app.signature ADD CONSTRAINT ck_signature_part11_method CHECK (level <> 'part11' OR auth_method = 'credential_and_second_factor');
ALTER TABLE app.signature ADD CONSTRAINT ck_signature_shared_method CHECK (device_class <> 'shared' OR auth_method <> 'session');
-- SG2: a superseded signature carries when and why; the event link only on a superseded signature
ALTER TABLE app.signature ADD CONSTRAINT ck_signature_superseded CHECK ((state = 'superseded') = (superseded_at IS NOT NULL) AND (superseded_at IS NULL) = (supersede_reason IS NULL) AND (superseded_by_event_id IS NULL OR state = 'superseded'));
ALTER TABLE app.signature ADD CONSTRAINT fk_signature_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.signature ADD CONSTRAINT fk_signature_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.signature ADD CONSTRAINT fk_signature_signer_user_id FOREIGN KEY (org_id, signer_user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.signature ADD CONSTRAINT fk_signature_meaning_id FOREIGN KEY (org_id, meaning_id) REFERENCES app.config_list_value (org_id, id);
-- one signed signature per subject, signer role and signer (several signers per record stay allowed)
CREATE UNIQUE INDEX ux_signature_signed ON app.signature (org_id, subject_type, subject_id, signer_role, signer_user_id) WHERE state = 'signed';
CREATE INDEX ix_signature_subject ON app.signature (org_id, subject_type, subject_id);
CREATE INDEX ix_signature_work_order_id ON app.signature (org_id, work_order_id);
CREATE INDEX ix_signature_signer_user_id ON app.signature (org_id, signer_user_id, signed_at DESC);
CREATE INDEX ix_signature_meaning_id ON app.signature (org_id, meaning_id);
ALTER TABLE app.signature ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.signature FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.signature AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.signature FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.signature TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.signature FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.signature FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.signature FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.signature FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'work_order_id', 'subject_type', 'subject_id', 'signer_user_id', 'created_at', 'created_by');
-- a signature is never added to a closed order (WW001); SG2 (supersede) is not blocked by the seal
CREATE TRIGGER tg_work_order_child_sealed BEFORE INSERT ON app.signature
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_child_sealed();

-- spec 10 and 10.1: the signature itself is never altered. The only change is SG2 (signed -> superseded with
-- superseded_at, supersede_reason and superseded_by_event_id); a superseded signature never changes (WW001).
CREATE FUNCTION app.tg_signature_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE keep text[] := ARRAY['state','superseded_at','superseded_by_event_id','supersede_reason','row_version','updated_at','updated_by'];
BEGIN
  IF OLD.state = 'superseded' THEN
    RAISE EXCEPTION 'signature % is superseded and cannot change', OLD.id USING ERRCODE = 'WW001';
  END IF;
  IF (to_jsonb(NEW) - keep) IS DISTINCT FROM (to_jsonb(OLD) - keep) THEN
    RAISE EXCEPTION 'signature % cannot change (a signature is never altered; supersede it)', OLD.id USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_signature_frozen BEFORE UPDATE ON app.signature
  FOR EACH ROW EXECUTE FUNCTION app.tg_signature_frozen();

-- ---------------------------------------------------------------- 2. work_order_safety_ack (append-only)
CREATE TABLE app.work_order_safety_ack (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  work_order_id uuid NOT NULL,
  user_id uuid NOT NULL,
  occurred_at timestamptz NOT NULL,
  recorded_at timestamptz DEFAULT now() NOT NULL,
  late_entry boolean DEFAULT false NOT NULL,
  late_reason text CHECK (late_reason IS NULL OR char_length(late_reason) BETWEEN 1 AND 500),
  snapshot jsonb DEFAULT '[]'::jsonb NOT NULL,
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.work_order_safety_ack ADD CONSTRAINT pk_work_order_safety_ack PRIMARY KEY (org_id, id);
ALTER TABLE app.work_order_safety_ack ADD CONSTRAINT ck_work_order_safety_ack_snapshot CHECK (jsonb_typeof(snapshot) = 'array' AND jsonb_array_length(snapshot) <= 200);
ALTER TABLE app.work_order_safety_ack ADD CONSTRAINT ck_work_order_safety_ack_late CHECK (late_reason IS NULL OR late_entry);
ALTER TABLE app.work_order_safety_ack ADD CONSTRAINT fk_work_order_safety_ack_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.work_order_safety_ack ADD CONSTRAINT fk_work_order_safety_ack_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.work_order_safety_ack ADD CONSTRAINT fk_work_order_safety_ack_user_id FOREIGN KEY (org_id, user_id) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_work_order_safety_ack_work_order_id ON app.work_order_safety_ack (org_id, work_order_id, recorded_at DESC);
CREATE INDEX ix_work_order_safety_ack_user_id ON app.work_order_safety_ack (org_id, user_id);
ALTER TABLE app.work_order_safety_ack ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.work_order_safety_ack FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.work_order_safety_ack AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.work_order_safety_ack FROM PUBLIC;
GRANT SELECT, INSERT ON app.work_order_safety_ack TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.work_order_safety_ack FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.work_order_safety_ack FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.work_order_safety_ack FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_order_safety_ack FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('work_order_id');
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.work_order_safety_ack FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();
CREATE TRIGGER tg_work_order_child_sealed BEFORE INSERT OR UPDATE ON app.work_order_safety_ack
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_child_sealed();

-- ---------------------------------------------------------------- 3. work_order_permit
CREATE TABLE app.work_order_permit (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  work_order_id uuid NOT NULL,
  permit_template_id uuid NOT NULL,
  permit_number text CHECK (permit_number IS NULL OR char_length(btrim(permit_number)) BETWEEN 1 AND 100),
  issued_at timestamptz NOT NULL,
  expires_at timestamptz NOT NULL,
  status text DEFAULT 'current' CHECK (status IN ('current','expired','cancelled')) NOT NULL,
  entered_by uuid NOT NULL,
  expired_at timestamptz,
  cancelled_at timestamptz,
  cancelled_by uuid,
  cancel_reason text CHECK (cancel_reason IS NULL OR char_length(btrim(cancel_reason)) BETWEEN 1 AND 500),
  client_time timestamptz,
  device_id text CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 100),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.work_order_permit ADD CONSTRAINT pk_work_order_permit PRIMARY KEY (org_id, id);
ALTER TABLE app.work_order_permit ADD CONSTRAINT ck_work_order_permit_validity CHECK (expires_at > issued_at);
ALTER TABLE app.work_order_permit ADD CONSTRAINT ck_work_order_permit_expired CHECK ((status = 'expired') = (expired_at IS NOT NULL));
ALTER TABLE app.work_order_permit ADD CONSTRAINT ck_work_order_permit_cancelled CHECK ((status = 'cancelled') = (cancelled_at IS NOT NULL) AND (cancelled_at IS NULL) = (cancelled_by IS NULL) AND (cancelled_at IS NULL) = (cancel_reason IS NULL));
ALTER TABLE app.work_order_permit ADD CONSTRAINT fk_work_order_permit_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.work_order_permit ADD CONSTRAINT fk_work_order_permit_work_order_id FOREIGN KEY (org_id, work_order_id) REFERENCES app.work_order (org_id, id);
ALTER TABLE app.work_order_permit ADD CONSTRAINT fk_work_order_permit_permit_template_id FOREIGN KEY (org_id, permit_template_id) REFERENCES app.permit_template (org_id, id);
ALTER TABLE app.work_order_permit ADD CONSTRAINT fk_work_order_permit_entered_by FOREIGN KEY (org_id, entered_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.work_order_permit ADD CONSTRAINT fk_work_order_permit_cancelled_by FOREIGN KEY (org_id, cancelled_by) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_work_order_permit_work_order_id ON app.work_order_permit (org_id, work_order_id, permit_template_id);
CREATE INDEX ix_work_order_permit_permit_template_id ON app.work_order_permit (org_id, permit_template_id);
CREATE INDEX ix_work_order_permit_entered_by ON app.work_order_permit (org_id, entered_by);
CREATE INDEX ix_work_order_permit_cancelled_by ON app.work_order_permit (org_id, cancelled_by) WHERE cancelled_by IS NOT NULL;
-- PermitExpiryJobs: the current permits whose expiry has passed, per organization
CREATE INDEX ix_work_order_permit_current_expiry ON app.work_order_permit (org_id, expires_at) WHERE status = 'current';
ALTER TABLE app.work_order_permit ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.work_order_permit FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.work_order_permit AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.work_order_permit FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.work_order_permit TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.work_order_permit FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.work_order_permit FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.work_order_permit FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
-- the permit identity never changes (a wrong permit is cancelled with a reason and entered again); the validity times may be
-- corrected while the permit is current
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_order_permit FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'work_order_id', 'permit_template_id', 'permit_number', 'entered_by', 'created_at', 'created_by');
CREATE TRIGGER tg_work_order_child_sealed BEFORE INSERT OR UPDATE ON app.work_order_permit
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_child_sealed();

-- spec 8: a permit moves only from current (to expired or cancelled); an expired or cancelled permit never changes (WW001)
CREATE FUNCTION app.tg_work_order_permit_terminal() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.status <> 'current' THEN
    RAISE EXCEPTION 'work order permit % is % and cannot change', OLD.id, OLD.status USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_work_order_permit_terminal BEFORE UPDATE ON app.work_order_permit
  FOR EACH ROW EXECUTE FUNCTION app.tg_work_order_permit_terminal();

-- ---------------------------------------------------------------- 4. the signature keys of steps and inspection records
-- a step or an inspection record names a signature of itself (subject_id = its id) on its own order; checked at commit
ALTER TABLE app.work_order_step ADD CONSTRAINT fk_work_order_step_signature_id FOREIGN KEY (org_id, work_order_id, id, signature_id)
  REFERENCES app.signature (org_id, work_order_id, subject_id, id) DEFERRABLE INITIALLY DEFERRED;
CREATE INDEX ix_work_order_step_signature_id ON app.work_order_step (org_id, signature_id) WHERE signature_id IS NOT NULL;
ALTER TABLE app.inspection_record ADD CONSTRAINT fk_inspection_record_inspector_signature_id FOREIGN KEY (org_id, work_order_id, id, inspector_signature_id)
  REFERENCES app.signature (org_id, work_order_id, subject_id, id) DEFERRABLE INITIALLY DEFERRED;
CREATE INDEX ix_inspection_record_inspector_signature_id ON app.inspection_record (org_id, inspector_signature_id) WHERE inspector_signature_id IS NOT NULL;

-- ---------------------------------------------------------------- 5. the shared-device flag of a sign-in session (F62)
ALTER TABLE app.session ADD COLUMN shared_device_declared boolean DEFAULT false NOT NULL;
ALTER TABLE app.session ADD CONSTRAINT ck_session_shared_device_declared CHECK (NOT shared_device_declared OR kind = 'staff');
DROP TRIGGER tg_immutable_keys ON app.session;
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.session FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys('shared_device_declared');
