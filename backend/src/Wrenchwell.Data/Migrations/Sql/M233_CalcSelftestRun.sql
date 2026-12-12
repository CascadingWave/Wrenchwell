-- M233 (Run 14 round R3, calculation self-test runs; Functional Spec Refrigerant R3 sections 2.5, 2.6 and 3.4; REF-26; Addendum RR10,
-- RC16; rulings F1328, F1329). The spec's proposed number M242 is taken as M233 (RC16). Additive only: M001-M130 and M200-M232 are not
-- edited; one new, empty table.
-- app.calc_selftest_run: one run of the shipped test vectors (pack content key calculation_test_vectors, F1328) through every registered
-- calculation, for the customer (POST /calculations/self-test). Append-only: never edited or deleted by any role
-- (tg_a_calc_selftest_run_frozen, platform.tg_reject_update_delete WW001, owner too; tg_reject_truncate); ww_app holds SELECT and INSERT only.
-- Columns: run_by (the person; actor_kind human only, refused 403 before insert for any other actor, the DB pins it); ran_at the DB clock
-- (set by the BEFORE INSERT stamp trigger tg_calc_selftest_run_stamp whatever the client sent); engine_version; vector_set_version,
-- vector_set_hash (sha256 hex of the canonical vector set), vector_status (draft | reviewed; RR10 "labelled draft until a practitioner
-- reviews"); cases_total, cases_passed, cases_failed; outcome (passed | failed) and failure_reason; result_hash (sha256 hex); results (a
-- JSON array of one object per case whose values are strings, or objects of strings for the actual result; at most 256 KB as text);
-- operation_id (replay: one row per client operation, ux_calc_selftest_run_operation); pack_content_version_id (the content version the
-- vectors came from, FK platform.pack_content_version, the M218 precedent).
-- Spec 2.6 CHECKs, with one disclosed refinement: spec 3.4 records a vector-hash mismatch as a FAILED run with reason vector_set_changed,
-- where the cases may not have run (cases_failed 0). So the outcome is passed exactly when no case failed AND there is no failure reason
-- (ck_calc_selftest_run_outcome), a failure reason only on a failed run, and a passed run ran at least one case.
-- Tenant-owned: composite PK (org_id, id), UUIDv7 CHECK, FORCE RLS ww_tenant_isolation, standard audit columns, an index on every FK.
-- Retention: record type calc_selftest_run (system-seed.json), module calculations, not regulated, purge false (spec 2.6).
-- Locks: one new, empty table; no existing table is altered.

CREATE TABLE app.calc_selftest_run (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  run_by uuid NOT NULL,
  actor_kind text DEFAULT 'human' CHECK (actor_kind = 'human') NOT NULL,
  ran_at timestamptz DEFAULT now() NOT NULL,
  engine_version text CHECK (char_length(btrim(engine_version)) BETWEEN 1 AND 60 AND char_length(engine_version) <= 60) NOT NULL,
  vector_set_version text CHECK (char_length(btrim(vector_set_version)) BETWEEN 1 AND 40 AND char_length(vector_set_version) <= 40) NOT NULL,
  vector_set_hash text CHECK (vector_set_hash ~ '^[0-9a-f]{64}$') NOT NULL,
  vector_status text CHECK (vector_status IN ('draft','reviewed')) NOT NULL,
  cases_total integer CHECK (cases_total >= 0) NOT NULL,
  cases_passed integer CHECK (cases_passed >= 0) NOT NULL,
  cases_failed integer CHECK (cases_failed >= 0) NOT NULL,
  outcome text CHECK (outcome IN ('passed','failed')) NOT NULL,
  failure_reason text CHECK (failure_reason IS NULL OR failure_reason ~ '^[a-z][a-z0-9_]{2,59}$'),
  result_hash text CHECK (result_hash ~ '^[0-9a-f]{64}$') NOT NULL,
  results jsonb DEFAULT '[]'::jsonb NOT NULL,
  operation_id uuid,
  pack_content_version_id uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.calc_selftest_run ADD CONSTRAINT pk_calc_selftest_run PRIMARY KEY (org_id, id);
-- the counts add up; passed exactly when no case failed and no failure reason; a passed run ran at least one case
ALTER TABLE app.calc_selftest_run ADD CONSTRAINT ck_calc_selftest_run_counts CHECK (cases_passed + cases_failed = cases_total);
ALTER TABLE app.calc_selftest_run ADD CONSTRAINT ck_calc_selftest_run_outcome CHECK (
  (outcome = 'passed') = (cases_failed = 0 AND failure_reason IS NULL)
  AND (outcome <> 'passed' OR cases_total > 0));
-- results: an array of case objects whose values are strings (or one nested object of strings, the actual result), at most 256 KB
ALTER TABLE app.calc_selftest_run ADD CONSTRAINT ck_calc_selftest_run_results CHECK (
  jsonb_typeof(results) = 'array'
  AND NOT jsonb_path_exists(results, '$[*] ? (@.type() != "object")')
  AND NOT jsonb_path_exists(results, '$[*].* ? (@.type() != "string" && @.type() != "object")')
  AND NOT jsonb_path_exists(results, '$[*].* ? (@.type() == "object").* ? (@.type() != "string")')
  AND octet_length(results::text) <= 262144);
ALTER TABLE app.calc_selftest_run ADD CONSTRAINT fk_calc_selftest_run_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.calc_selftest_run ADD CONSTRAINT fk_calc_selftest_run_run_by FOREIGN KEY (org_id, run_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.calc_selftest_run ADD CONSTRAINT fk_calc_selftest_run_pack_content_version_id FOREIGN KEY (pack_content_version_id) REFERENCES platform.pack_content_version (id);
-- replay: one row per client operation
CREATE UNIQUE INDEX ux_calc_selftest_run_operation ON app.calc_selftest_run (org_id, operation_id) WHERE operation_id IS NOT NULL;
-- the admin list, newest first (also the run_by key's index is below)
CREATE INDEX ix_calc_selftest_run_ran_at ON app.calc_selftest_run (org_id, ran_at);
CREATE INDEX ix_calc_selftest_run_run_by ON app.calc_selftest_run (org_id, run_by);
CREATE INDEX ix_calc_selftest_run_pack_content_version_id ON app.calc_selftest_run (pack_content_version_id) WHERE pack_content_version_id IS NOT NULL;
ALTER TABLE app.calc_selftest_run ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.calc_selftest_run FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.calc_selftest_run AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.calc_selftest_run FROM PUBLIC;
GRANT SELECT, INSERT ON app.calc_selftest_run TO ww_app; -- append-only: no UPDATE and no DELETE for the app role

-- the DB clock, whatever the client sent (a row of another organization than the context is left to the policy, K520)
CREATE FUNCTION app.tg_calc_selftest_run_stamp() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.org_id IS DISTINCT FROM NULLIF(current_setting('app.org_id', true), '')::uuid THEN
    RETURN NEW;
  END IF;
  NEW.ran_at := now();
  RETURN NEW;
END $$;
CREATE TRIGGER tg_calc_selftest_run_stamp BEFORE INSERT ON app.calc_selftest_run FOR EACH ROW EXECUTE FUNCTION app.tg_calc_selftest_run_stamp();
-- a stored run is never edited or deleted, by any role
CREATE TRIGGER tg_a_calc_selftest_run_frozen BEFORE UPDATE OR DELETE ON app.calc_selftest_run FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.calc_selftest_run FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
