-- M270 (Run 15 round R4, the written e-signature policy and its acknowledgment; Functional Spec Pack D R4 sections 3.1, 4.2, 8, 9 and 10
-- (proposed M290); REC-48; Addendum PD19, PD31, fork F1600: the next free number; fork F1614: the policy is a controlled document whose
-- "Controlled document type" list value is esign_policy). Additive only: M001-M130 and M200-M269 are not edited; one new, empty table.
-- app.policy_acknowledgment: append-only evidence that one person accepted one approved revision of a written policy document (RC1: a new
-- table, not a qualification scoped to the revision, because an administrator can edit or revoke a qualification).
-- Append-only: never edited or deleted by any role (tg_a_policy_acknowledgment_frozen, platform.tg_reject_update_delete WW001, owner too;
-- tg_reject_truncate; tg_immutable_keys guards id and org_id should the frozen trigger ever be dropped); ww_app holds SELECT and INSERT only.
-- One acknowledgment per person and revision: unique (org_id, user_id, document_id, revision_no) (the replay and concurrency guard; two
-- devices at once store one row, the other gets 23505 -> 409 already_acknowledged). A newer revision needs a new row.
-- A person acknowledges only for themself: ck_policy_acknowledgment_self (user_id = created_by = updated_by, 23514); the system actor never
-- acknowledges (ck_policy_acknowledgment_not_system, 23514). No administrator, support user, service account or job writes one for another.
-- Insert guard (tg_b_policy_acknowledgment_stamp, a trigger because it reads other tables; runs as the caller under RLS, so every read is
-- inside the caller's organization): acknowledged_at := clock_timestamp() (the DB clock, whatever the client sent); the revision named by
-- revision_id is the revision (document_id, revision_no) of the same organization and has been approved (state approved or superseded, never
-- a draft: ck_policy_acknowledgment_revision, WW001); file_sha256 equals the sha256 of the revision's file object as stored
-- (ck_policy_acknowledgment_file, WW001); the person is an active user of the organization (ck_policy_acknowledgment_person, WW001); a named
-- session is the person's own and is not a shared-device session (ck_policy_acknowledgment_session, WW001; RS-1: no acknowledgment on a
-- shared device). Which document types need an acknowledgment, whether the revision is the one in force and the pack gate stay with the
-- service (settings, PD19).
-- Columns: user_id, document_id, revision_id, revision_no, document_kind_code (snapshot of the controlled document type list value code at
-- the time, F1614; the column name of the spec kept), document_title (snapshot), file_sha256 (the revision file's hash as acknowledged),
-- signer_name_printed (snapshot), session_id, acknowledged_at. No policy text and no credential is stored here.
-- Retention: record type policy_acknowledgment (system-seed.json), module identity, regulated (the user_identity_attestation,
-- credential_reset_request and signing_lock convention for a person's accountability evidence; the spec's "regulated false" is raised,
-- conservative), purge false, follows nothing.
-- Tenant-owned: composite PK (org_id, id), UUIDv7 CHECK, FORCE RLS ww_tenant_isolation, standard audit columns, row_version (always 1), an
-- index on every FK leading with org_id. Composite FKs to app_user, document, document_revision (by id and by (document_id, revision_no))
-- and session of the same organization: another organization's document or revision is refused (WW001 from the insert trigger,
-- which cannot see it under RLS; the FK backs it).
-- No SECURITY DEFINER function is added.
-- Applied once through the EF migration history (the M233 / M255 / M265 shape: a plain CREATE TABLE, so the schema-doc generator reads it);
-- a second bootstrap finds M270 in the history and runs nothing.
-- Locks: one new, empty table; no existing table is altered (the FKs take SHARE ROW EXCLUSIVE on platform.organization, app.app_user,
-- app.document, app.document_revision and app.session for an instant).

CREATE TABLE app.policy_acknowledgment (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  user_id uuid NOT NULL,
  document_id uuid NOT NULL,
  revision_id uuid NOT NULL,
  revision_no integer CHECK (revision_no >= 1) NOT NULL,
  document_kind_code text CHECK (char_length(btrim(document_kind_code)) BETWEEN 1 AND 60) NOT NULL,
  document_title text CHECK (char_length(btrim(document_title)) BETWEEN 1 AND 200) NOT NULL,
  file_sha256 text CHECK (file_sha256 ~ '^[0-9a-f]{64}$') NOT NULL,
  signer_name_printed text CHECK (char_length(btrim(signer_name_printed)) BETWEEN 1 AND 200) NOT NULL,
  session_id uuid,
  acknowledged_at timestamptz DEFAULT clock_timestamp() NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version = 1) NOT NULL
);
ALTER TABLE app.policy_acknowledgment ADD CONSTRAINT pk_policy_acknowledgment PRIMARY KEY (org_id, id);
-- one acknowledgment per person and revision (replay and concurrency guard)
ALTER TABLE app.policy_acknowledgment ADD CONSTRAINT uq_policy_acknowledgment_user_revision UNIQUE (org_id, user_id, document_id, revision_no);
-- a person acknowledges only for themself; the system actor never acknowledges
ALTER TABLE app.policy_acknowledgment ADD CONSTRAINT ck_policy_acknowledgment_self CHECK (user_id = created_by AND updated_by = created_by);
ALTER TABLE app.policy_acknowledgment ADD CONSTRAINT ck_policy_acknowledgment_not_system CHECK (user_id <> '01900000-0000-7000-8000-000000000001'::uuid);
ALTER TABLE app.policy_acknowledgment ADD CONSTRAINT fk_policy_acknowledgment_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.policy_acknowledgment ADD CONSTRAINT fk_policy_acknowledgment_user_id FOREIGN KEY (org_id, user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.policy_acknowledgment ADD CONSTRAINT fk_policy_acknowledgment_document_id FOREIGN KEY (org_id, document_id) REFERENCES app.document (org_id, id);
ALTER TABLE app.policy_acknowledgment ADD CONSTRAINT fk_policy_acknowledgment_revision_id FOREIGN KEY (org_id, revision_id) REFERENCES app.document_revision (org_id, id);
-- the revision number is a revision of this document (uq_document_revision, M009)
ALTER TABLE app.policy_acknowledgment ADD CONSTRAINT fk_policy_acknowledgment_revision_no FOREIGN KEY (org_id, document_id, revision_no) REFERENCES app.document_revision (org_id, document_id, revision_no);
ALTER TABLE app.policy_acknowledgment ADD CONSTRAINT fk_policy_acknowledgment_session_id FOREIGN KEY (org_id, session_id) REFERENCES app.session (org_id, id);
-- uq_policy_acknowledgment_user_revision serves the user FK (leading org_id, user_id); the next serves the document and revision_no FKs and
-- the "who acknowledged this revision" read
CREATE INDEX ix_policy_acknowledgment_document_revision ON app.policy_acknowledgment (org_id, document_id, revision_no);
CREATE INDEX ix_policy_acknowledgment_revision_id ON app.policy_acknowledgment (org_id, revision_id);
CREATE INDEX ix_policy_acknowledgment_session_id ON app.policy_acknowledgment (org_id, session_id) WHERE session_id IS NOT NULL;
ALTER TABLE app.policy_acknowledgment ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.policy_acknowledgment FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.policy_acknowledgment AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.policy_acknowledgment FROM PUBLIC;
GRANT SELECT, INSERT ON app.policy_acknowledgment TO ww_app; -- append-only: no UPDATE and no DELETE for the app role

-- the DB clock, the approved revision of this document, its file hash as stored, an active person, the person's own non-shared session
CREATE FUNCTION app.tg_policy_acknowledgment_stamp() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  rev record;
  sha text;
  sess record;
BEGIN
  NEW.acknowledged_at := clock_timestamp();
  SELECT r.document_id, r.revision_no, r.state, r.file_object_id INTO rev
    FROM app.document_revision r WHERE r.org_id = NEW.org_id AND r.id = NEW.revision_id;
  IF NOT FOUND OR rev.document_id <> NEW.document_id OR rev.revision_no <> NEW.revision_no OR rev.state IS NULL
     OR rev.state NOT IN ('approved','superseded') THEN
    RAISE EXCEPTION 'policy acknowledgment %: the revision is not an approved revision % of the document', NEW.id, NEW.revision_no
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_policy_acknowledgment_revision';
  END IF;
  SELECT f.sha256 INTO sha FROM app.file_object f WHERE f.org_id = NEW.org_id AND f.id = rev.file_object_id;
  IF sha IS DISTINCT FROM NEW.file_sha256 THEN
    RAISE EXCEPTION 'policy acknowledgment %: the file hash is not the hash of the revision file as stored', NEW.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_policy_acknowledgment_file';
  END IF;
  IF NOT EXISTS (SELECT 1 FROM app.app_user u WHERE u.org_id = NEW.org_id AND u.id = NEW.user_id AND u.status = 'active') THEN
    RAISE EXCEPTION 'policy acknowledgment %: the person is not an active user of the organization', NEW.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_policy_acknowledgment_person';
  END IF;
  IF NEW.session_id IS NOT NULL THEN
    SELECT s.user_id, s.kind, s.shared_device_declared INTO sess FROM app.session s WHERE s.org_id = NEW.org_id AND s.id = NEW.session_id;
    IF NOT FOUND OR sess.user_id <> NEW.user_id OR sess.kind = 'shared_device' OR sess.shared_device_declared THEN
      RAISE EXCEPTION 'policy acknowledgment %: the session is not the person''s own personal session', NEW.id
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_policy_acknowledgment_session';
    END IF;
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_policy_acknowledgment_frozen BEFORE UPDATE OR DELETE ON app.policy_acknowledgment FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update_delete();
CREATE TRIGGER tg_b_policy_acknowledgment_stamp BEFORE INSERT ON app.policy_acknowledgment FOR EACH ROW EXECUTE FUNCTION app.tg_policy_acknowledgment_stamp();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.policy_acknowledgment FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.policy_acknowledgment FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
