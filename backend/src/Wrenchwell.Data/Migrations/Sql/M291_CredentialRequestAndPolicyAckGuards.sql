-- M291 (Run 16 round R4, carried fixes group 2; Functional Spec R4 sections 3 and 10 (proposed M2NN, the next free number after Run 16 R1
-- and R2: M284-M290); FX16-26 (RS-R16-26), FX16-27 (RS-R16-27); Run 15 below-the-bar notes 5 and 6). Additive in effect, tightening in
-- kind (both flagged RS): M001-M130 and M200-M290 are not edited (M266, M267 and M270 stay frozen). No new table, no new column, no grant
-- change, no row change; RLS, FORCE RLS, composite keys and the frozen, status and append-only triggers of both tables are untouched.
-- 1. FX16-26: app.credential_reset_request gains ck_credential_reset_request_unlock_signer CHECK (kind <> 'signing_unlock' OR
--    target_is_signer) NOT VALID (23514). M267's ck_credential_reset_request_second_admin keeps the two-person floor only while
--    target_is_signer is true; a row stored as non-signer is decided by its requester with no database stop. The database cannot derive
--    "signer" from the role tables without duplicating the holders query (SigningHolders.IsSignerAsync), so the service owns the
--    derivation (CredentialRequestService: create derives the flag, a signing unlock is always signer; apply re-derives it in
--    EnsureTwoPersonFloorAsync) and this CHECK catches the one case the row itself can prove: a signing unlock is always about a signer.
--    NOT VALID: existing rows are not re-checked (no scan); every new row and every later update of a row is checked. kind and
--    target_is_signer are immutable after insert (tg_a_credential_reset_request_frozen does not list them), so a stored row's answer never
--    changes; the service has always stored signing_unlock with true, so no existing row is expected to fail a later decision update.
-- 2. FX16-27: app.tg_policy_acknowledgment_stamp() is replaced (CREATE OR REPLACE; same name, same signature, so the M270 trigger
--    tg_b_policy_acknowledgment_stamp keeps calling it unchanged). The body is M270's unchanged except that a null session_id is now refused
--    (WW001, CONSTRAINT ck_policy_acknowledgment_session, the same name as the existing not-own-or-shared session refusal): an
--    acknowledgment is evidence the person accepted the revision on their own personal session (RS-1: none on a shared device), so a
--    writer that omits the session can no longer bypass the shared-device rule. The column stays nullable (no ALTER of the table, so no
--    table lock; append-only rows written before this change are untouched; none with a null session are expected). Check order kept:
--    revision, file hash, person, then session.
-- The function stays SECURITY INVOKER (runs as the caller under RLS, as in M270); no definer-rights function is added.
-- Applied once through the EF migration history; a second bootstrap finds M291 in the history and runs nothing.
-- Locks: ADD CONSTRAINT ... NOT VALID takes ACCESS EXCLUSIVE on app.credential_reset_request for an instant (no scan, no rewrite);
-- CREATE OR REPLACE FUNCTION takes no table lock (the next insert uses the new body).

-- 1. FX16-26: a signing unlock is always about a signer (backstop of the service derivation)
ALTER TABLE app.credential_reset_request ADD CONSTRAINT ck_credential_reset_request_unlock_signer CHECK (kind <> 'signing_unlock' OR target_is_signer) NOT VALID;

-- 2. FX16-27: the DB clock, the approved revision of this document, its file hash as stored, an active person, and a session that is named
--    and is the person's own non-shared session
CREATE OR REPLACE FUNCTION app.tg_policy_acknowledgment_stamp() RETURNS trigger LANGUAGE plpgsql AS $$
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
  IF NEW.session_id IS NULL THEN
    RAISE EXCEPTION 'policy acknowledgment %: a policy acknowledgment needs the person''s own personal session', NEW.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_policy_acknowledgment_session';
  END IF;
  SELECT s.user_id, s.kind, s.shared_device_declared INTO sess FROM app.session s WHERE s.org_id = NEW.org_id AND s.id = NEW.session_id;
  IF NOT FOUND OR sess.user_id <> NEW.user_id OR sess.kind = 'shared_device' OR sess.shared_device_declared THEN
    RAISE EXCEPTION 'policy acknowledgment %: the session is not the person''s own personal session', NEW.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_policy_acknowledgment_session';
  END IF;
  RETURN NEW;
END $$;
