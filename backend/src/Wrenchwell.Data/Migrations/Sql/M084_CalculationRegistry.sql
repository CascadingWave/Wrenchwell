-- M084 (Run 9 round R1, PEN-06 calculation registry, PEN-08 exact decimals, PEN-09 recompute in occurred-at order; Functional Spec
-- Pack enablement R1 sections 2.1, 3 and 8; Architecture Addendum Run 9 D1, D2, D3, D28, D29, D30; build forks K507, K510).
-- Additive only: M001-M083 are not edited. Nothing is deleted and no existing value is rewritten. Three new, empty tenant tables.
-- Every table follows the conventions of M080: composite primary key (org_id, id), UUIDv7 id, every foreign key carries org_id,
-- RLS ENABLE + FORCE with ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no DELETE grant (tg_reject_delete stops every role, WW002),
-- tg_reject_truncate, an index on every foreign key. Values are JSON STRINGS (D3: decimals carry their declared scale as text);
-- a CHECK refuses any other JSON type, so a binary number never reaches a stored calculation.
-- 1. app.calc_parameter_set: a pack's (or an organization's) parameter values for one calculation name and version, with a citation
--    and effective dates. draft > approved | withdrawn; approved > superseded (effective_to set by the approval of the next version);
--    an approved, superseded or withdrawn row never changes otherwise (WW003 ck_calc_parameter_set_frozen). Approved and superseded
--    rows of one code never overlap in time (WW001 ck_calc_parameter_set_overlap, an advisory-locked trigger: the PDM allows no
--    extensions, so no EXCLUDE). Approval by a person other than the drafter is enforced by the service (IApprovalPolicy).
-- 2. app.calc_run: one stored run (append-only: ww_app SELECT and INSERT only; tg_reject_update_delete refuses UPDATE and DELETE to
--    every role). A correction is a new run with supersedes_run_id (unique: a run is superseded at most once, PEN-06-AC2, AC8).
--    prior_run_ids: the exact prior runs a series calculation used (PEN-09: replay needs no query). actor_kind user or system_job only
--    (K507: AI, rules, service accounts, contacts and the operator console never run a calculation).
-- 3. app.calc_recompute_request: the operational queue of PEN-09 (one request per late trigger run; registration exemption,
--    operational scratch). pending > done | failed; failed > pending (retry).
-- Locks: three new, empty tables; foreign keys take SHARE ROW EXCLUSIVE on app.site and app.app_user briefly (catalog only).

-- ---------------------------------------------------------------- 1. calc_parameter_set (PEN-06, PEN-08-AC4)
CREATE TABLE app.calc_parameter_set (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  code text CHECK (code ~ '^[a-z][a-z0-9_]*(\.[a-z0-9_]+)*$' AND length(code) <= 120) NOT NULL,
  calculation_name text CHECK (calculation_name ~ '^[a-z][a-z0-9_]{1,59}$') NOT NULL,
  calculation_version integer CHECK (calculation_version >= 1) NOT NULL,
  set_version integer CHECK (set_version >= 1) NOT NULL,
  parameters jsonb CHECK (jsonb_typeof(parameters) = 'object') NOT NULL,
  citation text CHECK (length(btrim(citation)) BETWEEN 1 AND 500) NOT NULL,
  effective_from date NOT NULL,
  effective_to date,
  status text DEFAULT 'draft' CHECK (status IN ('draft','approved','superseded','withdrawn')) NOT NULL,
  pack_code text CHECK (pack_code IS NULL OR pack_code ~ '^[a-z][a-z0-9_]{1,59}$'),
  supersedes_id uuid,
  approved_by uuid,
  approved_at timestamptz,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.calc_parameter_set ADD CONSTRAINT pk_calc_parameter_set PRIMARY KEY (org_id, id);
-- every parameter value is a JSON string (D3)
ALTER TABLE app.calc_parameter_set ADD CONSTRAINT ck_calc_parameter_set_strings CHECK (NOT jsonb_path_exists(parameters, '$.* ? (@.type() != "string")'));
ALTER TABLE app.calc_parameter_set ADD CONSTRAINT ck_calc_parameter_set_dates CHECK (effective_to IS NULL OR effective_to > effective_from);
-- an approved or superseded set names its approver
ALTER TABLE app.calc_parameter_set ADD CONSTRAINT ck_calc_parameter_set_approval CHECK ((status IN ('approved','superseded')) = (approved_by IS NOT NULL AND approved_at IS NOT NULL));
ALTER TABLE app.calc_parameter_set ADD CONSTRAINT fk_calc_parameter_set_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.calc_parameter_set ADD CONSTRAINT fk_calc_parameter_set_supersedes_id FOREIGN KEY (org_id, supersedes_id) REFERENCES app.calc_parameter_set (org_id, id);
ALTER TABLE app.calc_parameter_set ADD CONSTRAINT fk_calc_parameter_set_approved_by FOREIGN KEY (org_id, approved_by) REFERENCES app.app_user (org_id, id);
CREATE UNIQUE INDEX ux_calc_parameter_set_version ON app.calc_parameter_set (org_id, code, set_version);
CREATE INDEX ix_calc_parameter_set_lookup ON app.calc_parameter_set (org_id, code, effective_from) WHERE status IN ('approved','superseded');
CREATE INDEX ix_calc_parameter_set_supersedes_id ON app.calc_parameter_set (org_id, supersedes_id) WHERE supersedes_id IS NOT NULL;
CREATE INDEX ix_calc_parameter_set_approved_by ON app.calc_parameter_set (org_id, approved_by) WHERE approved_by IS NOT NULL;
ALTER TABLE app.calc_parameter_set ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.calc_parameter_set FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.calc_parameter_set AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.calc_parameter_set FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.calc_parameter_set TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.calc_parameter_set FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.calc_parameter_set FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.calc_parameter_set FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.calc_parameter_set FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'code', 'calculation_name', 'calculation_version', 'set_version', 'pack_code', 'supersedes_id', 'created_at', 'created_by');

-- state guard: draft > approved | withdrawn (a draft may still be edited); approved > superseded with effective_to set from null;
-- a superseded or withdrawn set never changes again; an approved set changes only by that supersession
CREATE FUNCTION app.tg_calc_parameter_set_guard() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  keep text[] := ARRAY['row_version','updated_at','updated_by'];
BEGIN
  IF OLD.status IN ('superseded','withdrawn') THEN
    IF (to_jsonb(NEW) - keep) IS DISTINCT FROM (to_jsonb(OLD) - keep) THEN
      RAISE EXCEPTION 'Parameter set % is %; it never changes again', OLD.id, OLD.status USING ERRCODE = 'WW003', CONSTRAINT = 'ck_calc_parameter_set_frozen';
    END IF;
  ELSIF OLD.status = 'approved' THEN
    IF NOT (NEW.status = 'superseded' AND OLD.effective_to IS NULL AND NEW.effective_to IS NOT NULL
            AND (to_jsonb(NEW) - (keep || ARRAY['status','effective_to'])) = (to_jsonb(OLD) - (keep || ARRAY['status','effective_to']))) THEN
      RAISE EXCEPTION 'Approved parameter set % changes only by its supersession', OLD.id USING ERRCODE = 'WW003', CONSTRAINT = 'ck_calc_parameter_set_frozen';
    END IF;
  ELSIF NEW.status IS DISTINCT FROM OLD.status AND NEW.status NOT IN ('approved','withdrawn') THEN
    RAISE EXCEPTION 'Parameter set % cannot move from % to %', OLD.id, OLD.status, NEW.status USING ERRCODE = 'WW001', CONSTRAINT = 'ck_calc_parameter_set_transition';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_calc_parameter_set_guard BEFORE UPDATE ON app.calc_parameter_set FOR EACH ROW EXECUTE FUNCTION app.tg_calc_parameter_set_guard();

-- approved and superseded sets of one code never overlap in time ([effective_from, effective_to), open end = infinity)
CREATE FUNCTION app.tg_calc_parameter_set_no_overlap() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.status IN ('approved','superseded') THEN
    PERFORM pg_advisory_xact_lock(hashtextextended('calc_parameter_set:' || NEW.org_id::text || ':' || NEW.code, 0));
    IF EXISTS (
      SELECT 1 FROM app.calc_parameter_set s
      WHERE s.org_id = NEW.org_id AND s.code = NEW.code AND s.id <> NEW.id AND s.status IN ('approved','superseded')
        AND daterange(s.effective_from, s.effective_to, '[)') && daterange(NEW.effective_from, NEW.effective_to, '[)')) THEN
      RAISE EXCEPTION 'Parameter set % overlaps an approved set of code %', NEW.id, NEW.code USING ERRCODE = 'WW001', CONSTRAINT = 'ck_calc_parameter_set_overlap';
    END IF;
  END IF;
  RETURN NULL;
END $$;
CREATE CONSTRAINT TRIGGER ctrg_calc_parameter_set_no_overlap AFTER INSERT OR UPDATE ON app.calc_parameter_set
  FOR EACH ROW EXECUTE FUNCTION app.tg_calc_parameter_set_no_overlap();

-- ---------------------------------------------------------------- 2. calc_run (PEN-06, PEN-07, PEN-09; append-only)
CREATE TABLE app.calc_run (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  site_id uuid,
  calculation_name text CHECK (calculation_name ~ '^[a-z][a-z0-9_]{1,59}$') NOT NULL,
  calculation_version integer CHECK (calculation_version >= 1) NOT NULL,
  parameter_set_id uuid NOT NULL,
  inputs jsonb CHECK (jsonb_typeof(inputs) = 'object') NOT NULL,
  results jsonb CHECK (jsonb_typeof(results) = 'object') NOT NULL,
  prior_run_ids uuid[] DEFAULT '{}'::uuid[] NOT NULL,
  emitted_events text[] DEFAULT '{}'::text[] NOT NULL,
  as_of_date date NOT NULL,
  occurred_at timestamptz NOT NULL,
  actor_kind text CHECK (actor_kind IN ('user','system_job')) NOT NULL,
  subject_kind text CHECK (subject_kind IS NULL OR subject_kind ~ '^[a-z][a-z0-9_]{1,59}$'),
  subject_id uuid,
  series_key text CHECK (series_key IS NULL OR length(btrim(series_key)) BETWEEN 1 AND 200),
  input_hash text CHECK (input_hash ~ '^[0-9a-f]{64}$') NOT NULL,
  result_hash text CHECK (result_hash ~ '^[0-9a-f]{64}$') NOT NULL,
  chain_depth smallint DEFAULT 0 CHECK (chain_depth >= 0) NOT NULL,
  root_run_id uuid NOT NULL,
  supersedes_run_id uuid,
  correction_reason text CHECK (correction_reason IS NULL OR length(btrim(correction_reason)) BETWEEN 3 AND 1000),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.calc_run ADD CONSTRAINT pk_calc_run PRIMARY KEY (org_id, id);
-- D3: inputs and results hold JSON strings only (a JSON number is refused, PEN-06-AC3)
ALTER TABLE app.calc_run ADD CONSTRAINT ck_calc_run_input_strings CHECK (NOT jsonb_path_exists(inputs, '$.* ? (@.type() != "string")'));
ALTER TABLE app.calc_run ADD CONSTRAINT ck_calc_run_result_strings CHECK (NOT jsonb_path_exists(results, '$.* ? (@.type() != "string")'));
-- a subject is a kind and an id together; a correction carries its reason
ALTER TABLE app.calc_run ADD CONSTRAINT ck_calc_run_subject CHECK ((subject_kind IS NULL) = (subject_id IS NULL));
ALTER TABLE app.calc_run ADD CONSTRAINT ck_calc_run_correction CHECK ((supersedes_run_id IS NULL) = (correction_reason IS NULL));
ALTER TABLE app.calc_run ADD CONSTRAINT fk_calc_run_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.calc_run ADD CONSTRAINT fk_calc_run_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.calc_run ADD CONSTRAINT fk_calc_run_parameter_set_id FOREIGN KEY (org_id, parameter_set_id) REFERENCES app.calc_parameter_set (org_id, id);
ALTER TABLE app.calc_run ADD CONSTRAINT fk_calc_run_supersedes_run_id FOREIGN KEY (org_id, supersedes_run_id) REFERENCES app.calc_run (org_id, id);
ALTER TABLE app.calc_run ADD CONSTRAINT fk_calc_run_root_run_id FOREIGN KEY (org_id, root_run_id) REFERENCES app.calc_run (org_id, id) DEFERRABLE INITIALLY DEFERRED;
-- a run is superseded at most once (also the supersedes key's index)
CREATE UNIQUE INDEX ux_calc_run_supersedes ON app.calc_run (org_id, supersedes_run_id) WHERE supersedes_run_id IS NOT NULL;
CREATE INDEX ix_calc_run_site_id ON app.calc_run (org_id, site_id) WHERE site_id IS NOT NULL;
CREATE INDEX ix_calc_run_parameter_set_id ON app.calc_run (org_id, parameter_set_id);
CREATE INDEX ix_calc_run_root_run_id ON app.calc_run (org_id, root_run_id);
CREATE INDEX ix_calc_run_series ON app.calc_run (org_id, calculation_name, series_key, occurred_at) WHERE series_key IS NOT NULL;
CREATE INDEX ix_calc_run_subject ON app.calc_run (org_id, subject_kind, subject_id) WHERE subject_id IS NOT NULL;
ALTER TABLE app.calc_run ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.calc_run FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.calc_run AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.calc_run FROM PUBLIC;
GRANT SELECT, INSERT ON app.calc_run TO ww_app;
-- a stored run is never edited or deleted, by any role (PEN-06-AC2)
CREATE TRIGGER tg_a_calc_run_frozen BEFORE UPDATE OR DELETE ON app.calc_run FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.calc_run FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();

-- ---------------------------------------------------------------- 3. calc_recompute_request (PEN-09; operational queue)
CREATE TABLE app.calc_recompute_request (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  trigger_run_id uuid NOT NULL,
  calculation_name text CHECK (calculation_name ~ '^[a-z][a-z0-9_]{1,59}$') NOT NULL,
  series_key text CHECK (length(btrim(series_key)) BETWEEN 1 AND 200) NOT NULL,
  state text DEFAULT 'pending' CHECK (state IN ('pending','done','failed')) NOT NULL,
  attempts integer DEFAULT 0 CHECK (attempts >= 0) NOT NULL,
  last_error text CHECK (last_error IS NULL OR length(last_error) <= 500),
  done_at timestamptz,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.calc_recompute_request ADD CONSTRAINT pk_calc_recompute_request PRIMARY KEY (org_id, id);
ALTER TABLE app.calc_recompute_request ADD CONSTRAINT ck_calc_recompute_request_done CHECK ((state = 'done') = (done_at IS NOT NULL));
ALTER TABLE app.calc_recompute_request ADD CONSTRAINT fk_calc_recompute_request_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.calc_recompute_request ADD CONSTRAINT fk_calc_recompute_request_trigger_run_id FOREIGN KEY (org_id, trigger_run_id) REFERENCES app.calc_run (org_id, id);
-- one request per late trigger run (also the trigger key's index; PEN-09-AC3)
CREATE UNIQUE INDEX ux_calc_recompute_request_trigger ON app.calc_recompute_request (org_id, trigger_run_id);
CREATE INDEX ix_calc_recompute_request_pending ON app.calc_recompute_request (org_id, created_at) WHERE state = 'pending';
ALTER TABLE app.calc_recompute_request ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.calc_recompute_request FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.calc_recompute_request AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.calc_recompute_request FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.calc_recompute_request TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.calc_recompute_request FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.calc_recompute_request FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.calc_recompute_request FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.calc_recompute_request FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'trigger_run_id', 'calculation_name', 'series_key', 'created_at', 'created_by');
