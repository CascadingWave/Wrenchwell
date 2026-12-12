-- M265 (Run 15 round R1, the bulk signature verification run; Functional Spec Pack D R1 sections 3.2, 4.9 and 10; REC-12; Addendum PD17,
-- PD31, fork F1600). Additive only: M001-M130 and M200-M264 are not edited; one new, empty table.
-- app.signature_verification_run: one run of SignatureIntegrityService.VerifyAllAsync over both signature stores (app.signature with
-- app.signature_content, and app.record_signature) of one organization: the nightly job after the chain verify (trigger job), the
-- POST /audit/verify-signatures route (manual), Tools audit-verify after a restore (restore) and the install self-check (self_check).
-- Append-only: never edited or deleted by any role (tg_a_signature_verification_run_frozen, platform.tg_reject_update_delete WW001, owner
-- too; tg_reject_truncate; tg_immutable_keys guards id and org_id should the frozen trigger ever be dropped); ww_app holds SELECT and INSERT
-- only. A second run appends a second row (idempotent by design; two runs at once each append one row, no shared state).
-- Columns: started_at and finished_at (both written at insert; the job computes them; finished_at not before started_at); trigger (job,
-- manual, restore, self_check); checked_count, verified_count, mismatch_count (non-negative; verified and mismatched are disjoint subsets of
-- the checked rows); counts (a JSON object: by result and by store) and hash_alg_counts (a JSON object: by hash_alg identifier, PD17: the
-- identifier is recorded, never widened); first_mismatch (a JSON object {store, kind, signature_id, record_id, signer_user_id, signed_at,
-- result}, present exactly when mismatch_count > 0); mismatches (a JSON array of at most 50 items of the same shape, never more items than
-- mismatch_count); run_by (the person on a manual run, required then; null for the system job); actor_kind (the audit_event actor kinds,
-- M005). Ids, codes and counts only: no field value of a signed record and no credential is ever stored here.
-- Tenant-owned: composite PK (org_id, id), UUIDv7 CHECK, FORCE RLS ww_tenant_isolation, standard audit columns, an index on every FK.
-- Retention (PD17): record type signature_verification_run (system-seed.json), module records, not regulated, purge false: kept with the
-- audit trail, never purged, no retention stamp.
-- No SECURITY DEFINER function is added.
-- Applied once through the EF migration history (the M233 / M255 shape: a plain CREATE TABLE, so the schema-doc generator reads it); a
-- second bootstrap finds M265 in the history and runs nothing.
-- Locks: one new, empty table; no existing table is altered (the FKs take SHARE ROW EXCLUSIVE on platform.organization and app.app_user
-- for an instant).

CREATE TABLE app.signature_verification_run (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  started_at timestamptz NOT NULL,
  finished_at timestamptz NOT NULL,
  trigger text CHECK (trigger IN ('job','manual','restore','self_check')) NOT NULL,
  checked_count integer CHECK (checked_count >= 0) NOT NULL,
  verified_count integer CHECK (verified_count >= 0) NOT NULL,
  counts jsonb DEFAULT '{}'::jsonb CHECK (jsonb_typeof(counts) = 'object') NOT NULL,
  hash_alg_counts jsonb DEFAULT '{}'::jsonb CHECK (jsonb_typeof(hash_alg_counts) = 'object') NOT NULL,
  mismatch_count integer CHECK (mismatch_count >= 0) NOT NULL,
  first_mismatch jsonb CHECK (first_mismatch IS NULL OR jsonb_typeof(first_mismatch) = 'object'),
  mismatches jsonb DEFAULT '[]'::jsonb CHECK (jsonb_typeof(mismatches) = 'array' AND jsonb_array_length(mismatches) <= 50) NOT NULL,
  run_by uuid,
  actor_kind text CHECK (actor_kind IN ('user','service_account','system_job','operator','ai')) NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.signature_verification_run ADD CONSTRAINT pk_signature_verification_run PRIMARY KEY (org_id, id);
-- a run ends after it starts; verified and mismatched rows are disjoint subsets of the checked rows
ALTER TABLE app.signature_verification_run ADD CONSTRAINT ck_signature_verification_run_times CHECK (finished_at >= started_at);
ALTER TABLE app.signature_verification_run ADD CONSTRAINT ck_signature_verification_run_counts CHECK (verified_count + mismatch_count <= checked_count);
-- the first mismatch is present exactly when there is one; the sample never holds more items than the mismatches counted
ALTER TABLE app.signature_verification_run ADD CONSTRAINT ck_signature_verification_run_mismatch CHECK (
  (mismatch_count = 0) = (first_mismatch IS NULL)
  AND jsonb_array_length(mismatches) <= mismatch_count
  AND NOT jsonb_path_exists(mismatches, '$[*] ? (@.type() != "object")'));
-- a manual run names its person
ALTER TABLE app.signature_verification_run ADD CONSTRAINT ck_signature_verification_run_run_by CHECK (trigger <> 'manual' OR run_by IS NOT NULL);
ALTER TABLE app.signature_verification_run ADD CONSTRAINT fk_signature_verification_run_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.signature_verification_run ADD CONSTRAINT fk_signature_verification_run_run_by FOREIGN KEY (org_id, run_by) REFERENCES app.app_user (org_id, id);
-- the latest run of an organization (the self-check, the audit screen), newest first
CREATE INDEX ix_signature_verification_run_finished_at ON app.signature_verification_run (org_id, finished_at DESC);
CREATE INDEX ix_signature_verification_run_run_by ON app.signature_verification_run (org_id, run_by) WHERE run_by IS NOT NULL;
ALTER TABLE app.signature_verification_run ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.signature_verification_run FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.signature_verification_run AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.signature_verification_run FROM PUBLIC;
GRANT SELECT, INSERT ON app.signature_verification_run TO ww_app; -- append-only: no UPDATE and no DELETE for the app role

-- a stored run is never edited or deleted, by any role
CREATE TRIGGER tg_a_signature_verification_run_frozen BEFORE UPDATE OR DELETE ON app.signature_verification_run FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update_delete();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.signature_verification_run FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.signature_verification_run FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
