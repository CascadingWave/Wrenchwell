-- M095 (Run 9 round R3: PEN-19 to PEN-28, AM-05; Functional Spec Pack enablement R3 sections 2, 3, 8, as ruled by Addendum D7 to D12,
-- D33 to D36, D39 and forks K519 to K526). Additive only; no applied migration is edited (M001-M094 frozen; the M044 signature seal is not
-- touched: app.signature rows are never updated here, the new columns carry constant defaults and record_version stays NULL on legacy rows).
-- 1. app.signature (sealed, K519): hash_alg (default sha256-jcs), signer_actor_kind (default person, CHECK person, D9), record_version
--    (nullable); the K520 insert backstop (the signer is the person creating the row, never the system actor, an active user).
-- 2. app.signature_content (D33, K519): the canonical signed content of a work-order signature; append-only.
-- 3. app.session.first_signed_at (PEN-21, PEN-22): stamped once by the first signing of the session (refused to change once set, WW001).
-- 4. app.tenant_configuration.security_contact_role_id (PEN-23): the role whose holders receive security alerts with the administrators.
-- 5. New tenant tables: signature_slot_rule, record_slot_assignment, user_identity_attestation, external_account (K526: kind sign_only now,
--    external_read in R4), certification, status_clearance_rule, record_type_step_up_setting, procedure_authorization.
-- 6. app.record_signature (R2): a certification subject (pack_record_id nullable with an exactly-one CHECK), the slot rule, the group
--    flag, the separation override reason, the offline capture columns; auth_method also credential_in_session (K523 relaxed step-up, record
--    signature types only; the sealed app.signature CHECKs are NOT widened); one signature per single slot, one per person per group slot.
-- Locks: ALTER TABLE ADD COLUMN with constant defaults (catalog-only, no rewrite, no UPDATE trigger fires); new empty tables; constraint
-- swaps on app.record_signature (a test-only table so far) take a short ACCESS EXCLUSIVE lock.

-- ---------------------------------------------------------------- 1. app.signature (sealed): new columns and the K520 insert backstop
ALTER TABLE app.signature ADD COLUMN hash_alg text NOT NULL DEFAULT 'sha256-jcs' CONSTRAINT ck_signature_hash_alg CHECK (hash_alg IN ('sha256-jcs'));
ALTER TABLE app.signature ADD COLUMN signer_actor_kind text NOT NULL DEFAULT 'person' CONSTRAINT ck_signature_signer_actor_kind CHECK (signer_actor_kind = 'person');
ALTER TABLE app.signature ADD COLUMN record_version integer CONSTRAINT ck_signature_record_version CHECK (record_version IS NULL OR record_version >= 1);

CREATE FUNCTION app.tg_signature_signer() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  -- a row of another organization than the context is left to the policy (42501), so the backstop never masks the isolation answer
  IF NEW.org_id IS DISTINCT FROM NULLIF(current_setting('app.org_id', true), '')::uuid THEN
    RETURN NEW;
  END IF;
  IF NEW.signer_user_id IS DISTINCT FROM NEW.created_by THEN
    RAISE EXCEPTION 'signature %: the signer must be the person recording it', NEW.id USING ERRCODE = 'WW001', CONSTRAINT = 'ck_signature_signer';
  END IF;
  IF NEW.signer_user_id = '01900000-0000-7000-8000-000000000001'::uuid THEN
    RAISE EXCEPTION 'signature %: the system actor cannot sign', NEW.id USING ERRCODE = 'WW001', CONSTRAINT = 'ck_signature_signer';
  END IF;
  IF NOT EXISTS (SELECT 1 FROM app.app_user u WHERE u.org_id = NEW.org_id AND u.id = NEW.signer_user_id AND u.status = 'active') THEN
    RAISE EXCEPTION 'signature %: the signer is not an active person of the organization', NEW.id USING ERRCODE = 'WW001', CONSTRAINT = 'ck_signature_signer';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_signature_signer BEFORE INSERT ON app.signature FOR EACH ROW EXECUTE FUNCTION app.tg_signature_signer();

-- ---------------------------------------------------------------- 2. app.signature_content (append-only)
CREATE TABLE app.signature_content (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  signature_id uuid NOT NULL,
  signed_content jsonb CHECK (jsonb_typeof(signed_content) = 'object') NOT NULL,
  hash_alg text DEFAULT 'sha256-jcs' CHECK (hash_alg IN ('sha256-jcs')) NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.signature_content ADD CONSTRAINT pk_signature_content PRIMARY KEY (org_id, id);
ALTER TABLE app.signature_content ADD CONSTRAINT uq_signature_content_signature UNIQUE (org_id, signature_id);
ALTER TABLE app.signature_content ADD CONSTRAINT fk_signature_content_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.signature_content ADD CONSTRAINT fk_signature_content_signature_id FOREIGN KEY (org_id, signature_id) REFERENCES app.signature (org_id, id);
ALTER TABLE app.signature_content ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.signature_content FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.signature_content AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.signature_content FROM PUBLIC;
GRANT SELECT, INSERT ON app.signature_content TO ww_app;
CREATE TRIGGER tg_a_signature_content_frozen BEFORE UPDATE OR DELETE ON app.signature_content FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.signature_content FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();

-- ---------------------------------------------------------------- 3. app.session.first_signed_at (set once)
ALTER TABLE app.session ADD COLUMN first_signed_at timestamptz;
CREATE FUNCTION app.tg_session_first_signed_once() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.first_signed_at IS NOT NULL AND NEW.first_signed_at IS DISTINCT FROM OLD.first_signed_at THEN
    RAISE EXCEPTION 'session %: the first signing time is set once', NEW.id USING ERRCODE = 'WW001', CONSTRAINT = 'ck_session_first_signed_once';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_session_first_signed_once BEFORE UPDATE ON app.session FOR EACH ROW EXECUTE FUNCTION app.tg_session_first_signed_once();

-- ---------------------------------------------------------------- 4. app.tenant_configuration.security_contact_role_id
ALTER TABLE app.tenant_configuration ADD COLUMN security_contact_role_id uuid;
ALTER TABLE app.tenant_configuration ADD CONSTRAINT fk_tenant_configuration_security_contact_role_id FOREIGN KEY (org_id, security_contact_role_id) REFERENCES app.role (org_id, id);

-- ---------------------------------------------------------------- shared: a frozen row changes only in the named columns (bookkeeping columns aside; WW001)
CREATE FUNCTION app.tg_r3_frozen_except() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  o jsonb := to_jsonb(OLD);
  n jsonb := to_jsonb(NEW);
  c text;
BEGIN
  FOREACH c IN ARRAY TG_ARGV || ARRAY['updated_at', 'updated_by', 'row_version'] LOOP
    o := o - c;
    n := n - c;
  END LOOP;
  IF o IS DISTINCT FROM n THEN
    RAISE EXCEPTION '%.% %: only % may change', TG_TABLE_SCHEMA, TG_TABLE_NAME, OLD.id, array_to_string(TG_ARGV, ', ') USING ERRCODE = 'WW001';
  END IF;
  RETURN NEW;
END $$;

-- shared: the named columns are write-once (set once from null, never changed again; WW001)
CREATE FUNCTION app.tg_r3_write_once() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE c text;
BEGIN
  FOREACH c IN ARRAY TG_ARGV LOOP
    IF coalesce(to_jsonb(OLD) -> c, 'null'::jsonb) <> 'null'::jsonb AND to_jsonb(OLD) -> c IS DISTINCT FROM to_jsonb(NEW) -> c THEN
      RAISE EXCEPTION '%.% %: % is set once', TG_TABLE_SCHEMA, TG_TABLE_NAME, OLD.id, c USING ERRCODE = 'WW001';
    END IF;
  END LOOP;
  RETURN NEW;
END $$;

-- ---------------------------------------------------------------- 5a. signature_slot_rule
CREATE TABLE app.signature_slot_rule (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  record_type_id uuid NOT NULL,
  pack_code text CHECK (pack_code IS NULL OR pack_code ~ '^[a-z][a-z0-9_]{1,59}$'),
  slot_no integer CHECK (slot_no BETWEEN 1 AND 99) NOT NULL,
  slot_label text CHECK (char_length(btrim(slot_label)) BETWEEN 1 AND 100) NOT NULL,
  meaning_id uuid NOT NULL,
  meaning_code text CHECK (char_length(meaning_code) BETWEEN 1 AND 60) NOT NULL,
  signer_role text CHECK (signer_role IN ('completer','verifier','approver','inspector','acknowledger')) NOT NULL,
  required boolean DEFAULT true NOT NULL,
  signer_mode text DEFAULT 'single' CHECK (signer_mode IN ('single','group')) NOT NULL,
  min_signers integer CHECK (min_signers IS NULL OR min_signers >= 1),
  excluded_sets text[] DEFAULT '{}' CHECK (excluded_sets <@ ARRAY['performer','earlier_signer','procedure_user']::text[]) NOT NULL,
  procedure_ref_field text CHECK (procedure_ref_field IS NULL OR procedure_ref_field ~ '^[a-z][a-z0-9_]{0,59}$'),
  allow_override boolean DEFAULT false NOT NULL,
  override_notice_role_id uuid,
  require_identity_attestation boolean DEFAULT false NOT NULL,
  sign_only_max_days integer CHECK (sign_only_max_days IS NULL OR sign_only_max_days BETWEEN 1 AND 365),
  effective_from date NOT NULL,
  effective_to date,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.signature_slot_rule ADD CONSTRAINT pk_signature_slot_rule PRIMARY KEY (org_id, id);
ALTER TABLE app.signature_slot_rule ADD CONSTRAINT ck_signature_slot_rule_dates CHECK (effective_to IS NULL OR effective_to >= effective_from);
ALTER TABLE app.signature_slot_rule ADD CONSTRAINT ck_signature_slot_rule_group CHECK (signer_mode = 'group' OR min_signers IS NULL);
ALTER TABLE app.signature_slot_rule ADD CONSTRAINT fk_signature_slot_rule_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.signature_slot_rule ADD CONSTRAINT fk_signature_slot_rule_record_type_id FOREIGN KEY (record_type_id) REFERENCES rules.record_type (id);
ALTER TABLE app.signature_slot_rule ADD CONSTRAINT fk_signature_slot_rule_meaning_id FOREIGN KEY (org_id, meaning_id) REFERENCES app.config_list_value (org_id, id);
ALTER TABLE app.signature_slot_rule ADD CONSTRAINT fk_signature_slot_rule_override_notice_role_id FOREIGN KEY (org_id, override_notice_role_id) REFERENCES app.role (org_id, id);
CREATE UNIQUE INDEX ux_signature_slot_rule_in_force ON app.signature_slot_rule (org_id, record_type_id, slot_no) WHERE effective_to IS NULL;
CREATE INDEX ix_signature_slot_rule_record_type_id ON app.signature_slot_rule (record_type_id);
CREATE INDEX ix_signature_slot_rule_meaning_id ON app.signature_slot_rule (org_id, meaning_id);
CREATE INDEX ix_signature_slot_rule_override_notice_role_id ON app.signature_slot_rule (org_id, override_notice_role_id) WHERE override_notice_role_id IS NOT NULL;
ALTER TABLE app.signature_slot_rule ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.signature_slot_rule FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.signature_slot_rule AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.signature_slot_rule FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.signature_slot_rule TO ww_app;
CREATE TRIGGER tg_a_signature_slot_rule_frozen BEFORE UPDATE ON app.signature_slot_rule FOR EACH ROW EXECUTE FUNCTION app.tg_r3_frozen_except('effective_to');
CREATE TRIGGER tg_b_signature_slot_rule_write_once BEFORE UPDATE ON app.signature_slot_rule FOR EACH ROW EXECUTE FUNCTION app.tg_r3_write_once('effective_to');
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.signature_slot_rule FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.signature_slot_rule FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.signature_slot_rule FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();

-- ---------------------------------------------------------------- 5b. record_slot_assignment
CREATE TABLE app.record_slot_assignment (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  pack_record_id uuid NOT NULL,
  slot_no integer CHECK (slot_no BETWEEN 1 AND 99) NOT NULL,
  assigned_user_id uuid NOT NULL,
  assigned_by uuid NOT NULL,
  withdrawn_at timestamptz,
  withdrawn_by uuid,
  withdraw_reason text CHECK (withdraw_reason IS NULL OR char_length(btrim(withdraw_reason)) BETWEEN 3 AND 1000),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.record_slot_assignment ADD CONSTRAINT pk_record_slot_assignment PRIMARY KEY (org_id, id);
ALTER TABLE app.record_slot_assignment ADD CONSTRAINT ck_record_slot_assignment_withdrawn CHECK ((withdrawn_at IS NULL) = (withdrawn_by IS NULL) AND (withdrawn_at IS NULL) = (withdraw_reason IS NULL));
ALTER TABLE app.record_slot_assignment ADD CONSTRAINT fk_record_slot_assignment_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.record_slot_assignment ADD CONSTRAINT fk_record_slot_assignment_pack_record_id FOREIGN KEY (org_id, pack_record_id) REFERENCES app.pack_record (org_id, id);
ALTER TABLE app.record_slot_assignment ADD CONSTRAINT fk_record_slot_assignment_assigned_user_id FOREIGN KEY (org_id, assigned_user_id) REFERENCES app.app_user (org_id, id);
CREATE UNIQUE INDEX ux_record_slot_assignment_active ON app.record_slot_assignment (org_id, pack_record_id, slot_no, assigned_user_id) WHERE withdrawn_at IS NULL;
CREATE INDEX ix_record_slot_assignment_assigned_user_id ON app.record_slot_assignment (org_id, assigned_user_id);
ALTER TABLE app.record_slot_assignment ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.record_slot_assignment FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.record_slot_assignment AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.record_slot_assignment FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.record_slot_assignment TO ww_app;
CREATE TRIGGER tg_a_record_slot_assignment_frozen BEFORE UPDATE ON app.record_slot_assignment FOR EACH ROW EXECUTE FUNCTION app.tg_r3_frozen_except('withdrawn_at', 'withdrawn_by', 'withdraw_reason');
CREATE TRIGGER tg_b_record_slot_assignment_write_once BEFORE UPDATE ON app.record_slot_assignment FOR EACH ROW EXECUTE FUNCTION app.tg_r3_write_once('withdrawn_at', 'withdrawn_by', 'withdraw_reason');
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.record_slot_assignment FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.record_slot_assignment FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.record_slot_assignment FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();

-- ---------------------------------------------------------------- 5c. user_identity_attestation
CREATE TABLE app.user_identity_attestation (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  user_id uuid NOT NULL,
  method_code text CHECK (method_code ~ '^[a-z][a-z0-9_]{0,59}$') NOT NULL,
  verified_by_user_id uuid NOT NULL,
  verified_on date NOT NULL,
  note text CHECK (note IS NULL OR char_length(note) <= 1000),
  revoked_at timestamptz,
  revoked_by uuid,
  revoked_reason text CHECK (revoked_reason IS NULL OR char_length(btrim(revoked_reason)) BETWEEN 3 AND 1000),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.user_identity_attestation ADD CONSTRAINT pk_user_identity_attestation PRIMARY KEY (org_id, id);
-- PEN-23-AC3: an attestation is never self-made
ALTER TABLE app.user_identity_attestation ADD CONSTRAINT ck_user_identity_attestation_verifier CHECK (verified_by_user_id <> user_id);
ALTER TABLE app.user_identity_attestation ADD CONSTRAINT ck_user_identity_attestation_revoked CHECK ((revoked_at IS NULL) = (revoked_by IS NULL) AND (revoked_at IS NULL) = (revoked_reason IS NULL));
ALTER TABLE app.user_identity_attestation ADD CONSTRAINT fk_user_identity_attestation_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.user_identity_attestation ADD CONSTRAINT fk_user_identity_attestation_user_id FOREIGN KEY (org_id, user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.user_identity_attestation ADD CONSTRAINT fk_user_identity_attestation_verified_by_user_id FOREIGN KEY (org_id, verified_by_user_id) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_user_identity_attestation_user_id ON app.user_identity_attestation (org_id, user_id);
CREATE INDEX ix_user_identity_attestation_verified_by_user_id ON app.user_identity_attestation (org_id, verified_by_user_id);
ALTER TABLE app.user_identity_attestation ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.user_identity_attestation FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.user_identity_attestation AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.user_identity_attestation FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.user_identity_attestation TO ww_app;
CREATE TRIGGER tg_a_user_identity_attestation_frozen BEFORE UPDATE ON app.user_identity_attestation FOR EACH ROW EXECUTE FUNCTION app.tg_r3_frozen_except('revoked_at', 'revoked_by', 'revoked_reason');
CREATE TRIGGER tg_b_user_identity_attestation_write_once BEFORE UPDATE ON app.user_identity_attestation FOR EACH ROW EXECUTE FUNCTION app.tg_r3_write_once('revoked_at', 'revoked_by', 'revoked_reason');
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.user_identity_attestation FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.user_identity_attestation FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.user_identity_attestation FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();

-- ---------------------------------------------------------------- 5d. external_account (K526: one table; kind sign_only now, external_read in R4)
CREATE TABLE app.external_account (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  user_id uuid NOT NULL,
  kind text CHECK (kind IN ('sign_only','external_read')) NOT NULL,
  status text DEFAULT 'active' CHECK (status IN ('active','expired','deactivated')) NOT NULL,
  expires_at timestamptz NOT NULL,
  record_type_id uuid,
  slot_no integer CHECK (slot_no IS NULL OR slot_no BETWEEN 1 AND 99),
  slot_rule_id uuid,
  extended_count integer DEFAULT 0 CHECK (extended_count >= 0) NOT NULL,
  last_extension_reason text CHECK (last_extension_reason IS NULL OR char_length(btrim(last_extension_reason)) BETWEEN 3 AND 1000),
  deactivated_at timestamptz,
  deactivated_reason text CHECK (deactivated_reason IS NULL OR char_length(btrim(deactivated_reason)) BETWEEN 3 AND 1000),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.external_account ADD CONSTRAINT pk_external_account PRIMARY KEY (org_id, id);
ALTER TABLE app.external_account ADD CONSTRAINT uq_external_account_user UNIQUE (org_id, user_id);
-- a sign-only account names the record type and slot it may sign (D10)
ALTER TABLE app.external_account ADD CONSTRAINT ck_external_account_sign_only_slot CHECK (kind <> 'sign_only' OR (record_type_id IS NOT NULL AND slot_no IS NOT NULL));
ALTER TABLE app.external_account ADD CONSTRAINT fk_external_account_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.external_account ADD CONSTRAINT fk_external_account_user_id FOREIGN KEY (org_id, user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.external_account ADD CONSTRAINT fk_external_account_record_type_id FOREIGN KEY (record_type_id) REFERENCES rules.record_type (id);
ALTER TABLE app.external_account ADD CONSTRAINT fk_external_account_slot_rule_id FOREIGN KEY (org_id, slot_rule_id) REFERENCES app.signature_slot_rule (org_id, id);
CREATE INDEX ix_external_account_record_type_id ON app.external_account (record_type_id) WHERE record_type_id IS NOT NULL;
CREATE INDEX ix_external_account_slot_rule_id ON app.external_account (org_id, slot_rule_id) WHERE slot_rule_id IS NOT NULL;
CREATE INDEX ix_external_account_active_expiry ON app.external_account (org_id, expires_at) WHERE status = 'active';
ALTER TABLE app.external_account ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.external_account FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.external_account AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.external_account FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.external_account TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.external_account FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.external_account FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.external_account FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.external_account FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'user_id', 'kind', 'record_type_id', 'slot_no', 'created_at', 'created_by');
-- an account that left active never becomes active again (expired and deactivated are final)
CREATE FUNCTION app.tg_external_account_status() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.status <> 'active' AND NEW.status IS DISTINCT FROM OLD.status THEN
    RAISE EXCEPTION 'external account %: % is final', NEW.id, OLD.status USING ERRCODE = 'WW001', CONSTRAINT = 'ck_external_account_status_final';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_external_account_status BEFORE UPDATE ON app.external_account FOR EACH ROW EXECUTE FUNCTION app.tg_external_account_status();

-- ---------------------------------------------------------------- 5e. certification (append-only; a person only)
CREATE TABLE app.certification (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  certification_type_id uuid NOT NULL,
  certification_type_code text CHECK (char_length(certification_type_code) BETWEEN 1 AND 60) NOT NULL,
  certifier_user_id uuid NOT NULL,
  signer_actor_kind text DEFAULT 'person' CHECK (signer_actor_kind = 'person') NOT NULL,
  outcome text CHECK (outcome IN ('certified','repair_unnecessary','not_certified')) NOT NULL,
  subject_type text CHECK (subject_type IN ('asset','pack_record','work_order','location')) NOT NULL,
  subject_id uuid NOT NULL,
  site_id uuid NOT NULL,
  reason text CHECK (char_length(btrim(reason)) BETWEEN 3 AND 2000) NOT NULL,
  certified_at timestamptz NOT NULL,
  supersedes_certification_id uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.certification ADD CONSTRAINT pk_certification PRIMARY KEY (org_id, id);
ALTER TABLE app.certification ADD CONSTRAINT fk_certification_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.certification ADD CONSTRAINT fk_certification_certification_type_id FOREIGN KEY (org_id, certification_type_id) REFERENCES app.config_list_value (org_id, id);
ALTER TABLE app.certification ADD CONSTRAINT fk_certification_certifier_user_id FOREIGN KEY (org_id, certifier_user_id) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.certification ADD CONSTRAINT fk_certification_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.certification ADD CONSTRAINT fk_certification_supersedes_certification_id FOREIGN KEY (org_id, supersedes_certification_id) REFERENCES app.certification (org_id, id);
CREATE INDEX ix_certification_subject ON app.certification (org_id, subject_type, subject_id, certified_at);
CREATE INDEX ix_certification_certification_type_id ON app.certification (org_id, certification_type_id);
CREATE INDEX ix_certification_certifier_user_id ON app.certification (org_id, certifier_user_id);
CREATE INDEX ix_certification_site_id ON app.certification (org_id, site_id);
CREATE INDEX ix_certification_supersedes_certification_id ON app.certification (org_id, supersedes_certification_id) WHERE supersedes_certification_id IS NOT NULL;
ALTER TABLE app.certification ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.certification FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.certification AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.certification FROM PUBLIC;
GRANT SELECT, INSERT ON app.certification TO ww_app;
CREATE TRIGGER tg_a_certification_frozen BEFORE UPDATE OR DELETE ON app.certification FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.certification FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
-- K520 backstop: the certifier is the person creating the row, never the system actor, an active user (other organizations: the policy answers)
CREATE FUNCTION app.tg_certification_certifier() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.org_id IS DISTINCT FROM NULLIF(current_setting('app.org_id', true), '')::uuid THEN
    RETURN NEW;
  END IF;
  IF NEW.certifier_user_id IS DISTINCT FROM NEW.created_by OR NEW.certifier_user_id = '01900000-0000-7000-8000-000000000001'::uuid
     OR NOT EXISTS (SELECT 1 FROM app.app_user u WHERE u.org_id = NEW.org_id AND u.id = NEW.certifier_user_id AND u.status = 'active') THEN
    RAISE EXCEPTION 'certification %: the certifier must be the active person recording it', NEW.id USING ERRCODE = 'WW001', CONSTRAINT = 'ck_certification_certifier';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_a_certification_certifier BEFORE INSERT ON app.certification FOR EACH ROW EXECUTE FUNCTION app.tg_certification_certifier();

-- ---------------------------------------------------------------- 5f. status_clearance_rule
CREATE TABLE app.status_clearance_rule (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  record_type_id uuid NOT NULL,
  pack_code text CHECK (pack_code IS NULL OR pack_code ~ '^[a-z][a-z0-9_]{1,59}$'),
  status_code text CHECK (status_code ~ '^[a-z][a-z0-9_]{0,59}$') NOT NULL,
  certification_type_id uuid NOT NULL,
  certification_type_code text CHECK (char_length(certification_type_code) BETWEEN 1 AND 60) NOT NULL,
  template_code text CHECK (template_code IS NULL OR char_length(template_code) BETWEEN 1 AND 60),
  allow_override boolean DEFAULT false NOT NULL,
  effective_from date NOT NULL,
  effective_to date,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.status_clearance_rule ADD CONSTRAINT pk_status_clearance_rule PRIMARY KEY (org_id, id);
ALTER TABLE app.status_clearance_rule ADD CONSTRAINT ck_status_clearance_rule_dates CHECK (effective_to IS NULL OR effective_to >= effective_from);
ALTER TABLE app.status_clearance_rule ADD CONSTRAINT fk_status_clearance_rule_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.status_clearance_rule ADD CONSTRAINT fk_status_clearance_rule_record_type_id FOREIGN KEY (record_type_id) REFERENCES rules.record_type (id);
ALTER TABLE app.status_clearance_rule ADD CONSTRAINT fk_status_clearance_rule_certification_type_id FOREIGN KEY (org_id, certification_type_id) REFERENCES app.config_list_value (org_id, id);
CREATE UNIQUE INDEX ux_status_clearance_rule_in_force ON app.status_clearance_rule (org_id, record_type_id, status_code, coalesce(template_code, '')) WHERE effective_to IS NULL;
CREATE INDEX ix_status_clearance_rule_record_type_id ON app.status_clearance_rule (record_type_id);
CREATE INDEX ix_status_clearance_rule_certification_type_id ON app.status_clearance_rule (org_id, certification_type_id);
ALTER TABLE app.status_clearance_rule ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.status_clearance_rule FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.status_clearance_rule AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.status_clearance_rule FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.status_clearance_rule TO ww_app;
CREATE TRIGGER tg_a_status_clearance_rule_frozen BEFORE UPDATE ON app.status_clearance_rule FOR EACH ROW EXECUTE FUNCTION app.tg_r3_frozen_except('effective_to');
CREATE TRIGGER tg_b_status_clearance_rule_write_once BEFORE UPDATE ON app.status_clearance_rule FOR EACH ROW EXECUTE FUNCTION app.tg_r3_write_once('effective_to');
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.status_clearance_rule FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.status_clearance_rule FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.status_clearance_rule FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();

-- ---------------------------------------------------------------- 5g. record_type_step_up_setting (K523)
CREATE TABLE app.record_type_step_up_setting (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  record_type_id uuid NOT NULL,
  step_up_mode text CHECK (step_up_mode IN ('strict','session_relaxed')) NOT NULL,
  status text DEFAULT 'draft' CHECK (status IN ('draft','approved','superseded','withdrawn')) NOT NULL,
  effective_from date NOT NULL,
  reason text CHECK (char_length(btrim(reason)) BETWEEN 10 AND 1000) NOT NULL,
  drafted_by uuid NOT NULL,
  approved_by uuid,
  approved_at timestamptz,
  withdrawn_by uuid,
  withdrawn_at timestamptz,
  withdraw_reason text CHECK (withdraw_reason IS NULL OR char_length(btrim(withdraw_reason)) BETWEEN 3 AND 1000),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.record_type_step_up_setting ADD CONSTRAINT pk_record_type_step_up_setting PRIMARY KEY (org_id, id);
-- D35 / RS-3: a second administrator approves (never the drafter)
ALTER TABLE app.record_type_step_up_setting ADD CONSTRAINT ck_record_type_step_up_setting_second_admin CHECK (approved_by IS NULL OR approved_by <> drafted_by);
ALTER TABLE app.record_type_step_up_setting ADD CONSTRAINT fk_record_type_step_up_setting_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.record_type_step_up_setting ADD CONSTRAINT fk_record_type_step_up_setting_record_type_id FOREIGN KEY (record_type_id) REFERENCES rules.record_type (id);
ALTER TABLE app.record_type_step_up_setting ADD CONSTRAINT fk_record_type_step_up_setting_drafted_by FOREIGN KEY (org_id, drafted_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.record_type_step_up_setting ADD CONSTRAINT fk_record_type_step_up_setting_approved_by FOREIGN KEY (org_id, approved_by) REFERENCES app.app_user (org_id, id);
CREATE UNIQUE INDEX ux_record_type_step_up_setting_open_draft ON app.record_type_step_up_setting (org_id, record_type_id) WHERE status = 'draft';
CREATE INDEX ix_record_type_step_up_setting_record_type_id ON app.record_type_step_up_setting (record_type_id);
CREATE INDEX ix_record_type_step_up_setting_drafted_by ON app.record_type_step_up_setting (org_id, drafted_by);
CREATE INDEX ix_record_type_step_up_setting_approved_by ON app.record_type_step_up_setting (org_id, approved_by) WHERE approved_by IS NOT NULL;
ALTER TABLE app.record_type_step_up_setting ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.record_type_step_up_setting FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.record_type_step_up_setting AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.record_type_step_up_setting FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.record_type_step_up_setting TO ww_app;
CREATE TRIGGER tg_a_record_type_step_up_setting_frozen BEFORE UPDATE ON app.record_type_step_up_setting FOR EACH ROW EXECUTE FUNCTION app.tg_r3_frozen_except(
  'status', 'approved_by', 'approved_at', 'withdrawn_by', 'withdrawn_at', 'withdraw_reason');
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.record_type_step_up_setting FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.record_type_step_up_setting FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.record_type_step_up_setting FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();

-- ---------------------------------------------------------------- 5h. procedure_authorization
CREATE TABLE app.procedure_authorization (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  procedure_ref text CHECK (char_length(btrim(procedure_ref)) BETWEEN 1 AND 100) NOT NULL,
  user_id uuid NOT NULL,
  basis text CHECK (basis IN ('assigned','authorized')) NOT NULL,
  effective_from date NOT NULL,
  effective_to date,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.procedure_authorization ADD CONSTRAINT pk_procedure_authorization PRIMARY KEY (org_id, id);
ALTER TABLE app.procedure_authorization ADD CONSTRAINT ck_procedure_authorization_dates CHECK (effective_to IS NULL OR effective_to >= effective_from);
ALTER TABLE app.procedure_authorization ADD CONSTRAINT fk_procedure_authorization_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.procedure_authorization ADD CONSTRAINT fk_procedure_authorization_user_id FOREIGN KEY (org_id, user_id) REFERENCES app.app_user (org_id, id);
CREATE INDEX ix_procedure_authorization_ref ON app.procedure_authorization (org_id, procedure_ref, user_id);
CREATE INDEX ix_procedure_authorization_user_id ON app.procedure_authorization (org_id, user_id);
ALTER TABLE app.procedure_authorization ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.procedure_authorization FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.procedure_authorization AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.procedure_authorization FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.procedure_authorization TO ww_app;
CREATE TRIGGER tg_a_procedure_authorization_frozen BEFORE UPDATE ON app.procedure_authorization FOR EACH ROW EXECUTE FUNCTION app.tg_r3_frozen_except('effective_to');
CREATE TRIGGER tg_b_procedure_authorization_write_once BEFORE UPDATE ON app.procedure_authorization FOR EACH ROW EXECUTE FUNCTION app.tg_r3_write_once('effective_to');
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.procedure_authorization FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.procedure_authorization FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.procedure_authorization FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();

-- ---------------------------------------------------------------- 6. app.record_signature (R2) gains the R3 columns
ALTER TABLE app.record_signature ALTER COLUMN pack_record_id DROP NOT NULL;
ALTER TABLE app.record_signature ADD COLUMN subject_kind text NOT NULL DEFAULT 'pack_record' CONSTRAINT ck_record_signature_subject_kind CHECK (subject_kind IN ('pack_record','certification'));
ALTER TABLE app.record_signature ADD COLUMN certification_id uuid;
ALTER TABLE app.record_signature ADD COLUMN slot_rule_id uuid;
ALTER TABLE app.record_signature ADD COLUMN slot_group boolean NOT NULL DEFAULT false;
ALTER TABLE app.record_signature ADD COLUMN override_reason text CONSTRAINT ck_record_signature_override_reason CHECK (override_reason IS NULL OR char_length(btrim(override_reason)) BETWEEN 10 AND 1000);
ALTER TABLE app.record_signature ADD COLUMN captured_offline boolean NOT NULL DEFAULT false;
ALTER TABLE app.record_signature ADD COLUMN client_time timestamptz;
ALTER TABLE app.record_signature ADD COLUMN device_id text CONSTRAINT ck_record_signature_device_id CHECK (device_id IS NULL OR char_length(device_id) BETWEEN 1 AND 200);
-- exactly one subject (a pack record, or a certification)
ALTER TABLE app.record_signature ADD CONSTRAINT ck_record_signature_subject CHECK (
  (subject_kind = 'pack_record' AND pack_record_id IS NOT NULL AND certification_id IS NULL)
  OR (subject_kind = 'certification' AND certification_id IS NOT NULL AND pack_record_id IS NULL));
ALTER TABLE app.record_signature ADD CONSTRAINT fk_record_signature_certification_id FOREIGN KEY (org_id, certification_id) REFERENCES app.certification (org_id, id);
ALTER TABLE app.record_signature ADD CONSTRAINT fk_record_signature_slot_rule_id FOREIGN KEY (org_id, slot_rule_id) REFERENCES app.signature_slot_rule (org_id, id);
CREATE UNIQUE INDEX ux_record_signature_single_slot ON app.record_signature (org_id, pack_record_id, slot_no) WHERE slot_no IS NOT NULL AND NOT slot_group;
CREATE UNIQUE INDEX ux_record_signature_group_signer ON app.record_signature (org_id, pack_record_id, slot_no, signer_user_id) WHERE slot_no IS NOT NULL;
CREATE UNIQUE INDEX ux_record_signature_certification ON app.record_signature (org_id, certification_id) WHERE certification_id IS NOT NULL;
CREATE INDEX ix_record_signature_slot_rule_id ON app.record_signature (org_id, slot_rule_id) WHERE slot_rule_id IS NOT NULL;
-- K523: the relaxed rule adds credential_in_session (record signature types only; a Part 11 signature is still two components or in-session)
ALTER TABLE app.record_signature DROP CONSTRAINT record_signature_auth_method_check;
ALTER TABLE app.record_signature ADD CONSTRAINT ck_record_signature_auth_method CHECK (auth_method IN ('session','credential','pin','credential_and_second_factor','credential_in_session'));
ALTER TABLE app.record_signature DROP CONSTRAINT ck_record_signature_part11_method;
ALTER TABLE app.record_signature ADD CONSTRAINT ck_record_signature_part11_method_r3 CHECK (level <> 'part11' OR auth_method IN ('credential_and_second_factor','credential_in_session'));
