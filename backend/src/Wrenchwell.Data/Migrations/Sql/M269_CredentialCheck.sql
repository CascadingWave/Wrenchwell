-- M269 (Run 15 round R3, the periodic authenticator check; Functional Spec Pack D R3 sections 3.1 (proposed M282), 4.3, 4.4 and 10; REC-34,
-- REC-35; Addendum PD12, PD31, fork F1600: the next free number). Additive only: M001-M130 and M200-M268 are not edited; one new, empty table.
-- app.credential_check: one periodic check that a person holding a signing permission still holds the enrolled authenticator app
-- (CredentialCheckJobs, while the pack is on and security.credential_check_interval_days > 0). The job inserts one row per person, kind and
-- due date (unique: the job run twice stores one row); the person completes a pending row with a code (POST /account/credential-check).
-- Results: pending (the person has a verified active authenticator app), passed, failed (no_active_factor at insert, or wrong_code_final),
-- lapsed (a pending row past due_on, reason lapsed), not_testable (other factors but no authenticator app, reason no_authenticator_app;
-- PD12: passkeys are listed, never tested).
-- Moves (tg_b_credential_check_state, WW001): inserted pending, failed or not_testable; pending moves once to passed, failed or lapsed; every
-- other row never changes. While pending only result, checked_at, reason_code and factor_id may change (tg_a_credential_check_frozen,
-- app.tg_r3_frozen_except, WW001; bookkeeping columns aside). requested_at := now() at insert and checked_at := now() when it is first set
-- (the DB clock, whatever the caller sent). factor_id, when set, is an app.mfa_factor of the same person and of the check's kind (a trigger:
-- it reads another table). Never deleted (tg_reject_delete WW002, no DELETE grant), never truncated; id and org_id immutable.
-- State consistency (CHECK): pending carries no check time, reason or factor; passed carries its check time and factor and no reason; failed
-- carries reason no_active_factor or wrong_code_final; lapsed carries reason lapsed and no check time; not_testable carries reason
-- no_authenticator_app, no check time and no factor. No code, secret or counter is ever stored here.
-- Retention: record type credential_check (system-seed.json), module identity, regulated (the credential_reset_request and
-- user_identity_attestation convention), purge false.
-- Tenant-owned: composite PK (org_id, id), UUIDv7 CHECK, FORCE RLS ww_tenant_isolation, standard audit columns, row_version, an index on
-- every FK. No SECURITY DEFINER function is added (the state trigger runs as the caller, inside the caller's organization under RLS).
-- Applied once through the EF migration history (the M233 / M255 / M265 shape: a plain CREATE TABLE, so the schema-doc generator reads it);
-- a second bootstrap finds M269 in the history and runs nothing.
-- Locks: one new, empty table; no existing table is altered (the FKs take SHARE ROW EXCLUSIVE on platform.organization, app.app_user and
-- app.mfa_factor for an instant).

CREATE TABLE app.credential_check (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  user_id uuid NOT NULL,
  kind text DEFAULT 'authenticator_app' CHECK (kind IN ('authenticator_app')) NOT NULL,
  due_on date NOT NULL,
  requested_at timestamptz DEFAULT now() NOT NULL,
  checked_at timestamptz,
  result text DEFAULT 'pending' CHECK (result IN ('pending','passed','failed','lapsed','not_testable')) NOT NULL,
  reason_code text CHECK (reason_code IS NULL OR reason_code IN ('no_active_factor','no_authenticator_app','lapsed','wrong_code_final')),
  factor_id uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.credential_check ADD CONSTRAINT pk_credential_check PRIMARY KEY (org_id, id);
-- one check per person, kind and due date: the job is idempotent
ALTER TABLE app.credential_check ADD CONSTRAINT uq_credential_check_user_kind_due_on UNIQUE (org_id, user_id, kind, due_on);
-- each result carries exactly its own facts (IS TRUE: a null reason_code must fail the CHECK, not pass it as unknown)
ALTER TABLE app.credential_check ADD CONSTRAINT ck_credential_check_state CHECK ((
  CASE result
    WHEN 'pending' THEN checked_at IS NULL AND reason_code IS NULL AND factor_id IS NULL
    WHEN 'passed' THEN checked_at IS NOT NULL AND factor_id IS NOT NULL AND reason_code IS NULL
    WHEN 'failed' THEN reason_code IN ('no_active_factor','wrong_code_final')
    WHEN 'lapsed' THEN reason_code = 'lapsed' AND checked_at IS NULL
    ELSE reason_code = 'no_authenticator_app' AND checked_at IS NULL AND factor_id IS NULL
  END) IS TRUE);
ALTER TABLE app.credential_check ADD CONSTRAINT ck_credential_check_checked_at CHECK (checked_at IS NULL OR checked_at >= requested_at);
ALTER TABLE app.credential_check ADD CONSTRAINT fk_credential_check_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.credential_check ADD CONSTRAINT fk_credential_check_user_id FOREIGN KEY (org_id, user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.credential_check ADD CONSTRAINT fk_credential_check_factor_id FOREIGN KEY (org_id, factor_id) REFERENCES app.mfa_factor (org_id, id);
-- user_id is served by uq_credential_check_user_kind_due_on (leading org_id, user_id)
CREATE INDEX ix_credential_check_factor_id ON app.credential_check (org_id, factor_id) WHERE factor_id IS NOT NULL;
-- the lapse job (pending rows past due_on)
CREATE INDEX ix_credential_check_pending_due_on ON app.credential_check (org_id, due_on) WHERE result = 'pending';
-- the administrator list (GET /credential-checks?result=) and the access review snapshot
CREATE INDEX ix_credential_check_attention ON app.credential_check (org_id, result, requested_at DESC) WHERE result IN ('failed','lapsed','not_testable');
ALTER TABLE app.credential_check ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.credential_check FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.credential_check AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.credential_check FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.credential_check TO ww_app; -- never deleted: no DELETE for the app role; UPDATE only for the one move

-- inserted pending, failed or not_testable; pending moves once to passed, failed or lapsed; the DB clock stamps; the factor is the person's
CREATE FUNCTION app.tg_credential_check_state() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  f record;
BEGIN
  IF TG_OP = 'INSERT' THEN
    IF NEW.result NOT IN ('pending','failed','not_testable') THEN
      RAISE EXCEPTION 'credential check % cannot be inserted %', NEW.id, NEW.result USING ERRCODE = 'WW001', CONSTRAINT = 'ck_credential_check_move';
    END IF;
    NEW.requested_at := now();
    IF NEW.checked_at IS NOT NULL THEN NEW.checked_at := now(); END IF;
  ELSE
    IF OLD.result <> 'pending' THEN
      RAISE EXCEPTION 'credential check % is % and cannot change', OLD.id, OLD.result USING ERRCODE = 'WW001', CONSTRAINT = 'ck_credential_check_move';
    END IF;
    IF NEW.result NOT IN ('pending','passed','failed','lapsed') THEN
      RAISE EXCEPTION 'credential check % cannot move from pending to %', OLD.id, NEW.result USING ERRCODE = 'WW001', CONSTRAINT = 'ck_credential_check_move';
    END IF;
    IF NEW.checked_at IS NOT NULL AND OLD.checked_at IS NULL THEN NEW.checked_at := now(); END IF;
  END IF;
  IF NEW.factor_id IS NOT NULL THEN
    SELECT m.user_id, m.kind INTO f FROM app.mfa_factor m WHERE m.org_id = NEW.org_id AND m.id = NEW.factor_id;
    IF NOT FOUND OR f.user_id <> NEW.user_id OR f.kind <> NEW.kind THEN
      RAISE EXCEPTION 'credential check %: factor % is not a % factor of the person', NEW.id, NEW.factor_id, NEW.kind
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_credential_check_factor';
    END IF;
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_credential_check_frozen BEFORE UPDATE ON app.credential_check FOR EACH ROW EXECUTE FUNCTION app.tg_r3_frozen_except(
  'result', 'checked_at', 'reason_code', 'factor_id');
CREATE TRIGGER tg_b_credential_check_state BEFORE INSERT OR UPDATE ON app.credential_check FOR EACH ROW EXECUTE FUNCTION app.tg_credential_check_state();
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.credential_check FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.credential_check FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.credential_check FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.credential_check FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
