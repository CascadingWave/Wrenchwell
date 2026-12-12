-- M266 (Run 15 round R2, credential reset by two people; Functional Spec Pack D R2 sections 3.1, 4.2 and 10 (proposed M270) merged with
-- R3 section 3.1 (proposed M280) per RC1 and Developer fork F1602, R3 names winning; REC-20, REC-32; Addendum PD31, fork F1600: the next
-- free number). Additive only: M001-M130 and M200-M265 are not edited; one new, empty table.
-- app.credential_reset_request: one request by an administrator to reset another person's credential (kinds password_recall and
-- second_factor_reset built in R2; factor_deauthorize, recovery_codes_void and signing_unlock built in R3 without a second migration).
-- Mutable, status moves once: inserted pending; then pending to applied, rejected, withdrawn or expired, once; a terminal row never changes
-- (tg_a_credential_reset_request_status, WW001). While pending only the decision columns may change (tg_a_credential_reset_request_frozen,
-- app.tg_r3_frozen_except, WW001): status, decided_by, decided_at, decision_reason, applied_at, single_administrator, signing_lock_id
-- (bookkeeping columns aside). Never deleted (tg_reject_delete WW002, no DELETE grant), never truncated; id and org_id immutable.
-- Two people (database floor): the decider is never the target, and never the requester unless single_administrator (no second
-- administrator existed and the requester applied it; flagged). A withdrawal leaves decided_by null (the requester's act; updated_by names
-- the person). One pending request per (org_id, target_user_id, kind).
-- target_factor_id (FK app.mfa_factor) is required exactly for kind factor_deauthorize. signing_lock_id is allowed only on kind
-- signing_unlock and has NO FK here: app.signing_lock arrives in R3, whose migration adds fk_credential_reset_request_signing_lock_id.
-- Retention: record type credential_reset_request (system-seed.json), module identity, regulated (the user_identity_attestation
-- convention), purge false. No credential, secret or code is ever stored here: ids, kinds, states, reasons and times only.
-- Tenant-owned: composite PK (org_id, id), UUIDv7 CHECK, FORCE RLS ww_tenant_isolation, standard audit columns, row_version, an index on
-- every FK. No SECURITY DEFINER function is added.
-- Applied once through the EF migration history (the M233 / M255 / M265 shape: a plain CREATE TABLE, so the schema-doc generator reads it);
-- a second bootstrap finds M266 in the history and runs nothing.
-- Locks: one new, empty table; no existing table is altered (the FKs take SHARE ROW EXCLUSIVE on platform.organization, app.app_user and
-- app.mfa_factor for an instant).

CREATE TABLE app.credential_reset_request (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  target_user_id uuid NOT NULL,
  kind text CHECK (kind IN ('password_recall','second_factor_reset','factor_deauthorize','recovery_codes_void','signing_unlock')) NOT NULL,
  target_factor_id uuid,
  status text DEFAULT 'pending' CHECK (status IN ('pending','applied','rejected','withdrawn','expired')) NOT NULL,
  reason text CHECK (char_length(btrim(reason)) BETWEEN 10 AND 1000) NOT NULL,
  requested_by uuid NOT NULL,
  requested_at timestamptz DEFAULT now() NOT NULL,
  target_is_signer boolean NOT NULL,
  single_administrator boolean DEFAULT false NOT NULL,
  decided_by uuid,
  decided_at timestamptz,
  decision_reason text CHECK (decision_reason IS NULL OR char_length(btrim(decision_reason)) BETWEEN 3 AND 1000),
  applied_at timestamptz,
  expires_at timestamptz NOT NULL,
  signing_lock_id uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.credential_reset_request ADD CONSTRAINT pk_credential_reset_request PRIMARY KEY (org_id, id);
-- two people: the decider is never the target, and never the requester unless the single-administrator flag is set
ALTER TABLE app.credential_reset_request ADD CONSTRAINT ck_credential_reset_request_target_not_decider CHECK (decided_by IS NULL OR decided_by <> target_user_id);
ALTER TABLE app.credential_reset_request ADD CONSTRAINT ck_credential_reset_request_second_admin CHECK (decided_by IS NULL OR single_administrator OR decided_by <> requested_by);
-- the flag marks only an applied row the requester applied alone
ALTER TABLE app.credential_reset_request ADD CONSTRAINT ck_credential_reset_request_single_admin CHECK (
  NOT single_administrator OR (status = 'applied' AND decided_by = requested_by));
-- a factor is named exactly for a factor deauthorization; a signing lock only on a signing unlock
ALTER TABLE app.credential_reset_request ADD CONSTRAINT ck_credential_reset_request_target_factor CHECK ((kind = 'factor_deauthorize') = (target_factor_id IS NOT NULL));
ALTER TABLE app.credential_reset_request ADD CONSTRAINT ck_credential_reset_request_signing_lock CHECK (signing_lock_id IS NULL OR kind = 'signing_unlock');
ALTER TABLE app.credential_reset_request ADD CONSTRAINT ck_credential_reset_request_expiry CHECK (expires_at > requested_at);
-- state consistency: pending carries no decision; every terminal row has its decision time; applied and rejected name their decider;
-- withdrawn and expired have none; only applied has applied_at
ALTER TABLE app.credential_reset_request ADD CONSTRAINT ck_credential_reset_request_state CHECK (
  CASE status
    WHEN 'pending' THEN decided_by IS NULL AND decided_at IS NULL AND decision_reason IS NULL AND applied_at IS NULL
    WHEN 'applied' THEN decided_by IS NOT NULL AND decided_at IS NOT NULL AND applied_at IS NOT NULL
    WHEN 'rejected' THEN decided_by IS NOT NULL AND decided_at IS NOT NULL AND applied_at IS NULL
    ELSE decided_by IS NULL AND decided_at IS NOT NULL AND applied_at IS NULL
  END);
ALTER TABLE app.credential_reset_request ADD CONSTRAINT ck_credential_reset_request_withdrawn CHECK (status <> 'withdrawn' OR decided_by IS NULL);
ALTER TABLE app.credential_reset_request ADD CONSTRAINT ck_credential_reset_request_decided_at CHECK (decided_at IS NULL OR decided_at >= requested_at);
ALTER TABLE app.credential_reset_request ADD CONSTRAINT fk_credential_reset_request_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.credential_reset_request ADD CONSTRAINT fk_credential_reset_request_target_user_id FOREIGN KEY (org_id, target_user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.credential_reset_request ADD CONSTRAINT fk_credential_reset_request_requested_by FOREIGN KEY (org_id, requested_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.credential_reset_request ADD CONSTRAINT fk_credential_reset_request_decided_by FOREIGN KEY (org_id, decided_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.credential_reset_request ADD CONSTRAINT fk_credential_reset_request_target_factor_id FOREIGN KEY (org_id, target_factor_id) REFERENCES app.mfa_factor (org_id, id);
-- one pending request per person and kind
CREATE UNIQUE INDEX ux_credential_reset_request_pending ON app.credential_reset_request (org_id, target_user_id, kind) WHERE status = 'pending';
-- the expiry job and the pending list (oldest expiry first)
CREATE INDEX ix_credential_reset_request_pending_expires_at ON app.credential_reset_request (org_id, expires_at) WHERE status = 'pending';
CREATE INDEX ix_credential_reset_request_target_user_id ON app.credential_reset_request (org_id, target_user_id, requested_at DESC);
CREATE INDEX ix_credential_reset_request_requested_by ON app.credential_reset_request (org_id, requested_by);
CREATE INDEX ix_credential_reset_request_decided_by ON app.credential_reset_request (org_id, decided_by) WHERE decided_by IS NOT NULL;
CREATE INDEX ix_credential_reset_request_target_factor_id ON app.credential_reset_request (org_id, target_factor_id) WHERE target_factor_id IS NOT NULL;
CREATE INDEX ix_credential_reset_request_signing_lock_id ON app.credential_reset_request (org_id, signing_lock_id) WHERE signing_lock_id IS NOT NULL;
ALTER TABLE app.credential_reset_request ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.credential_reset_request FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.credential_reset_request AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.credential_reset_request FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.credential_reset_request TO ww_app; -- never deleted: no DELETE for the app role

-- status moves once: a request is inserted pending; pending moves to one terminal value; a terminal row never changes (WW001)
CREATE FUNCTION app.tg_credential_reset_request_status() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF TG_OP = 'INSERT' THEN
    IF NEW.status <> 'pending' THEN
      RAISE EXCEPTION 'credential reset request % must be inserted pending, not %', NEW.id, NEW.status USING ERRCODE = 'WW001', CONSTRAINT = 'ck_credential_reset_request_status_move';
    END IF;
    RETURN NEW;
  END IF;
  IF OLD.status <> 'pending' THEN
    RAISE EXCEPTION 'credential reset request % is % and cannot change', OLD.id, OLD.status USING ERRCODE = 'WW001', CONSTRAINT = 'ck_credential_reset_request_status_move';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_credential_reset_request_frozen BEFORE UPDATE ON app.credential_reset_request FOR EACH ROW EXECUTE FUNCTION app.tg_r3_frozen_except(
  'status', 'decided_by', 'decided_at', 'decision_reason', 'applied_at', 'single_administrator', 'signing_lock_id');
CREATE TRIGGER tg_a_credential_reset_request_status BEFORE INSERT OR UPDATE ON app.credential_reset_request FOR EACH ROW EXECUTE FUNCTION app.tg_credential_reset_request_status();
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.credential_reset_request FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.credential_reset_request FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.credential_reset_request FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.credential_reset_request FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
