-- M268 (Run 15 round R3, signing disabled after repeated failed attempts; Functional Spec Pack D R3 sections 3.1 (proposed M281), 4.1, 4.2,
-- 4.9 and 10; REC-33, REC-32; Addendum PD12, PD31, fork F1600: the next free number). Additive only: M001-M130 and M200-M267 are not edited;
-- one new, empty table and one new FK on app.credential_reset_request (M266, created in this run; the FK M266 deferred to this migration).
-- app.signing_lock: one row each time a person's failed signing attempts inside signature.failure_window_minutes reached
-- signature.failure_disable_count (rule data, 0 = off). While the row is open (cleared_at null) every signature of that person is refused
-- (signature_disabled_pending_reset). Only an applied signing_unlock credential reset request clears it; break-glass never does.
-- Insert once, then one transition (clear), then frozen: inserted open (the cleared columns null; locked_at := now(), the DB clock, whatever
-- the caller sent); the only update sets cleared_at, cleared_by and cleared_by_request_id together, once (cleared_at := now()); a cleared row
-- never changes again (tg_a_signing_lock_frozen app.tg_r3_frozen_except, tg_b_signing_lock_state, WW001). Never deleted (tg_reject_delete
-- WW002, no DELETE grant), never truncated; id and org_id immutable. History is kept: a later lock of the same person is a new row.
-- Clear integrity (tg_b_signing_lock_state, a trigger because it reads another table): cleared_by_request_id names a credential reset request
-- of the same organization with kind signing_unlock, status applied, target_user_id = this lock's user_id and signing_lock_id = this lock;
-- cleared_by is that request's decider. So the service marks the request applied first and clears the lock second, in one transaction.
-- One open lock per (org_id, user_id) (partial unique index): a race of two failure units inserts one row, the other gets 23505.
-- Columns: user_id (the person), locked_at, failures (the count that crossed the threshold), window_minutes (the rule value then),
-- record_type, record_id, site_id (the attempt that crossed the count; record_id null when the subject has no id), cleared_at, cleared_by,
-- cleared_by_request_id. Ids, codes, counts and times only: no password, code, PIN or typed name.
-- Retention: record type signing_lock (system-seed.json), module identity, regulated (the credential_reset_request and
-- user_identity_attestation convention), purge false.
-- Tenant-owned: composite PK (org_id, id), UUIDv7 CHECK, FORCE RLS ww_tenant_isolation, standard audit columns, row_version, an index on
-- every FK. No SECURITY DEFINER function is added (the state trigger runs as the caller, inside the caller's organization under RLS).
-- Applied once through the EF migration history (the M233 / M255 / M265 shape: a plain CREATE TABLE, so the schema-doc generator reads it);
-- a second bootstrap finds M268 in the history and runs nothing.
-- Locks: one new, empty table; the new FK on app.credential_reset_request takes SHARE ROW EXCLUSIVE on it and on app.signing_lock for an
-- instant (validation reads the rows of a table that is empty before R2 ships); the other FKs take SHARE ROW EXCLUSIVE on
-- platform.organization, app.app_user, app.site and app.credential_reset_request for an instant.

CREATE TABLE app.signing_lock (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  user_id uuid NOT NULL,
  locked_at timestamptz DEFAULT now() NOT NULL,
  failures smallint CHECK (failures BETWEEN 1 AND 1000) NOT NULL,
  window_minutes smallint CHECK (window_minutes BETWEEN 1 AND 10080) NOT NULL,
  record_type text CHECK (record_type ~ '^[a-z][a-z0-9_]{0,99}$') NOT NULL,
  record_id uuid,
  site_id uuid,
  cleared_at timestamptz,
  cleared_by uuid,
  cleared_by_request_id uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.signing_lock ADD CONSTRAINT pk_signing_lock PRIMARY KEY (org_id, id);
-- a clear sets the three columns together; it is after the lock; nobody clears their own lock
ALTER TABLE app.signing_lock ADD CONSTRAINT ck_signing_lock_cleared CHECK (
  (cleared_at IS NULL AND cleared_by IS NULL AND cleared_by_request_id IS NULL)
  OR (cleared_at IS NOT NULL AND cleared_by IS NOT NULL AND cleared_by_request_id IS NOT NULL));
ALTER TABLE app.signing_lock ADD CONSTRAINT ck_signing_lock_cleared_at CHECK (cleared_at IS NULL OR cleared_at >= locked_at);
ALTER TABLE app.signing_lock ADD CONSTRAINT ck_signing_lock_not_self CHECK (cleared_by IS NULL OR cleared_by <> user_id);
ALTER TABLE app.signing_lock ADD CONSTRAINT fk_signing_lock_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.signing_lock ADD CONSTRAINT fk_signing_lock_user_id FOREIGN KEY (org_id, user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.signing_lock ADD CONSTRAINT fk_signing_lock_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.signing_lock ADD CONSTRAINT fk_signing_lock_cleared_by FOREIGN KEY (org_id, cleared_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.signing_lock ADD CONSTRAINT fk_signing_lock_cleared_by_request_id FOREIGN KEY (org_id, cleared_by_request_id) REFERENCES app.credential_reset_request (org_id, id);
-- one open lock per person (the race of two failure units stores one row)
CREATE UNIQUE INDEX ux_signing_lock_open ON app.signing_lock (org_id, user_id) WHERE cleared_at IS NULL;
-- the person's lock history, newest first (the latest cleared_at bounds the failure count, spec 4.2)
CREATE INDEX ix_signing_lock_user_id ON app.signing_lock (org_id, user_id, locked_at DESC);
CREATE INDEX ix_signing_lock_site_id ON app.signing_lock (org_id, site_id) WHERE site_id IS NOT NULL;
CREATE INDEX ix_signing_lock_cleared_by ON app.signing_lock (org_id, cleared_by) WHERE cleared_by IS NOT NULL;
-- one request clears at most one lock
CREATE UNIQUE INDEX ux_signing_lock_cleared_by_request_id ON app.signing_lock (org_id, cleared_by_request_id) WHERE cleared_by_request_id IS NOT NULL;
ALTER TABLE app.signing_lock ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.signing_lock FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.signing_lock AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.signing_lock FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.signing_lock TO ww_app; -- never deleted: no DELETE for the app role; UPDATE only for the one clear

-- inserted open on the DB clock; cleared once, by an applied signing_unlock request about this lock and this person; then frozen (WW001)
CREATE FUNCTION app.tg_signing_lock_state() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  r record;
BEGIN
  IF TG_OP = 'INSERT' THEN
    IF NEW.cleared_at IS NOT NULL OR NEW.cleared_by IS NOT NULL OR NEW.cleared_by_request_id IS NOT NULL THEN
      RAISE EXCEPTION 'signing lock % must be inserted open', NEW.id USING ERRCODE = 'WW001', CONSTRAINT = 'ck_signing_lock_state';
    END IF;
    NEW.locked_at := now();
    RETURN NEW;
  END IF;
  IF OLD.cleared_at IS NOT NULL THEN
    RAISE EXCEPTION 'signing lock % is cleared and cannot change', OLD.id USING ERRCODE = 'WW001', CONSTRAINT = 'ck_signing_lock_state';
  END IF;
  IF NEW.cleared_at IS NULL THEN
    IF NEW.cleared_by IS NOT NULL OR NEW.cleared_by_request_id IS NOT NULL THEN
      RAISE EXCEPTION 'signing lock % is cleared only by setting cleared_at, cleared_by and cleared_by_request_id together', OLD.id USING ERRCODE = 'WW001', CONSTRAINT = 'ck_signing_lock_state';
    END IF;
    RETURN NEW;
  END IF;
  SELECT q.kind, q.status, q.target_user_id, q.signing_lock_id, q.decided_by INTO r
    FROM app.credential_reset_request q WHERE q.org_id = NEW.org_id AND q.id = NEW.cleared_by_request_id;
  IF NOT FOUND OR r.kind <> 'signing_unlock' OR r.status <> 'applied' OR r.target_user_id <> NEW.user_id
     OR r.signing_lock_id IS DISTINCT FROM NEW.id OR r.decided_by IS DISTINCT FROM NEW.cleared_by THEN
    RAISE EXCEPTION 'signing lock % is cleared only by an applied signing_unlock request about this lock and person, decided by the clearer', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_signing_lock_clear_request';
  END IF;
  NEW.cleared_at := now();
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_signing_lock_frozen BEFORE UPDATE ON app.signing_lock FOR EACH ROW EXECUTE FUNCTION app.tg_r3_frozen_except(
  'cleared_at', 'cleared_by', 'cleared_by_request_id');
CREATE TRIGGER tg_b_signing_lock_state BEFORE INSERT OR UPDATE ON app.signing_lock FOR EACH ROW EXECUTE FUNCTION app.tg_signing_lock_state();
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.signing_lock FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.signing_lock FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.signing_lock FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.signing_lock FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();

-- the FK M266 deferred: a signing_unlock request names the lock it clears (ix_credential_reset_request_signing_lock_id, M266, serves it)
ALTER TABLE app.credential_reset_request ADD CONSTRAINT fk_credential_reset_request_signing_lock_id FOREIGN KEY (org_id, signing_lock_id) REFERENCES app.signing_lock (org_id, id);
