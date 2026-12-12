-- M069 (Run 6 round R1, the reporting foundation: RPT-07, RPT-08, RPT-13, RPT-14; Functional Spec Reporting v1 sections 4.1,
-- 4.2, 5.1, 6.1; Run 6 Architecture Addendum D5, D22, A3, A4, C-14, F-20; R1 build contract section 4, forks K281, K282).
-- Additive only: M001-M068 are not edited. Nothing is deleted and no existing value is rewritten. KPI figures are exact
-- decimals numeric(18,4). Every NEW table: composite primary key (org_id, id), UUIDv7 id, every foreign key carries org_id, RLS
-- ENABLE + FORCE with ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no DELETE grant (tg_reject_delete, WW002),
-- tg_reject_truncate, tg_immutable_keys (WW003), an index on every foreign key. Rule errors of the guard triggers are WW001
-- with the constraint label (the code every earlier state guard uses; the API maps WW001 and WW003 to 409).
-- 1. app.kpi_definition (spec 4.1; retained, retire only): code ^[a-z][a-z0-9_.]{2,59}$ unique per organization
--    (uq_kpi_definition_code) and equal to the platform default code; name 2 to 120; family work | pm | reliability | cost |
--    inventory | purchasing | data_quality | compliance; unit percent | count | hours | days | usd | ratio; direction up | down |
--    none (A3); grain site_period | site | asset_class | priority | asset | part; compute_key (the KpiComputeRegistry code);
--    needs_cost (a usd KPI always needs cost, ck_kpi_definition_needs_cost_unit); source_note up to 500; platform_default (a
--    platform default is never retired, ck_kpi_definition_platform_default). Retired exactly with when, who and why
--    (ck_kpi_definition_retired); a retirement is final (tg_kpi_definition_guard, WW001 ck_kpi_definition_retired_final).
--    code, compute_key, family, unit and platform_default immutable (WW003). Mutable: name, direction, grain, needs_cost,
--    source_note, the retirement.
-- 2. app.kpi_definition_version (spec 4.2, A4; retained): version_no >= 1 unique per KPI (uq_kpi_version_no; the service
--    assigns max + 1); status draft | approved | superseded; parameters (a JSON object, validated by the KpiFormula of the code
--    in the service); formula_text 20 to 2000, inclusion_rules 1 to 2000 and time_basis 1 to 500, all built by the server;
--    effective_from; effective_to set once (an empty window, effective_from - 1, is allowed: a version replaced before it took
--    effect); change_reason 5 to 500, required from version 2 (ck_kpi_version_change_reason); citation up to 300. Approved
--    exactly with who and when (ck_kpi_version_approved), never by the drafter (ck_kpi_version_separate_approver, 409
--    kpi_self_approval). Seeded version 1 (the platform defaults, citation "orchestrator default 2026-11-09, to confirm") is
--    inserted approved without a person: approved_at is the seeding time, approved_by stays null (ck_kpi_version_approver;
--    from version 2 an approval always names its approver). superseded_at and superseded_reason replaced | discarded |
--    rejected together exactly when superseded (ck_kpi_version_superseded); superseded_note 3 to 500 is the reject or
--    withdraw reason, required for discarded and rejected (ck_kpi_version_superseded_note); superseded_by_version_id names the
--    replacing version of the same KPI, only when replaced. One draft per KPI (ux_kpi_version_one_draft, 409
--    kpi_draft_exists) and one approved version per KPI and effective date (ux_kpi_version_effective). K282: the version a new
--    approval replaces is superseded (replaced) AT APPROVAL and its effective_to bounds its use, so the version in force on a
--    date reads effective_from / effective_to of the approved and replaced versions (ix_kpi_version_in_force), never the
--    status alone. tg_kpi_version_guard (after tg_immutable_keys): a new row is a draft (version 1 may be inserted approved,
--    the seed) (ck_kpi_version_insert); status moves only draft > approved (with the approver), draft > superseded
--    (discarded or rejected) and approved > superseded (replaced) (ck_kpi_version_transition); each move writes only its own
--    columns and a superseded version never changes again (ck_kpi_version_final); effective_to is set once
--    (ck_kpi_version_effective_to_once). kpi_definition_id, version_no, parameters, formula_text, inclusion_rules, time_basis,
--    effective_from, change_reason, citation, created_at and created_by immutable (WW003). Grants SELECT, INSERT, UPDATE.
-- 3. app.kpi_target (spec 5.1, C-14, F-20; retained): a KPI's target for one site or org-wide (site_id null); value >= 0;
--    direction higher_is_better | lower_is_better (stored from the KPI direction at set time; a KPI with direction none takes
--    no target, 422 kpi_no_direction in the service); effective_from; effective_to set once (tg_kpi_target_guard, WW001
--    ck_kpi_target_final / ck_kpi_target_effective_to_once): a change is a new row plus effective_to on the previous one. No
--    asset_class column (asset-class targets are not built, 422 scope_not_supported). One open target per KPI and scope
--    (ux_kpi_target_open, the null site counted once). note up to 300; set_by (the person) and set_at.
-- 4. app.kpi_snapshot (spec 6.1, A3, K281; retained, APPEND-ONLY: ww_app SELECT and INSERT only, tg_reject_update stops every
--    role, WW001): one computed value of a KPI for a scope (site, or all with no site, ck_kpi_snapshot_scope) and a closed
--    period (day | week | month, period_end >= period_start). kpi_definition_version_id is the version in force on
--    period_end and belongs to the same KPI (composite key). numerator / denominator (additive) and value numeric(18,4);
--    reason_code not_available | not_set_up | no_data | restricted exactly when value is null (ck_kpi_snapshot_value).
--    excluded (a JSON object of excluded-record counts), excluded_count, not_available_count >= 0; computed_at (the as-of). A
--    recompute is a NEW row naming supersedes_id (a snapshot of the same KPI, scope and period, tg_kpi_snapshot_rules WW001
--    ck_kpi_snapshot_supersedes_key) with compute_reason 5 to 300 (ck_kpi_snapshot_compute_reason). Current = the row no other
--    row supersedes: a row is superseded at most once (ux_kpi_snapshot_supersedes) and there is one first row per KPI, scope,
--    site, period kind and period start (ux_kpi_snapshot_first; a unique violation in the job = already computed). job_run_id
--    is the job's run id (no key: the snapshot job writes a heartbeat, not a job record).
-- Locks: four new, empty tables; no existing table is touched.

-- ---------------------------------------------------------------- 1. kpi_definition
CREATE TABLE app.kpi_definition (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  code text CHECK (code ~ '^[a-z][a-z0-9_.]{2,59}$') NOT NULL,
  name text CHECK (char_length(btrim(name)) BETWEEN 2 AND 120) NOT NULL,
  family text CHECK (family IN ('work','pm','reliability','cost','inventory','purchasing','data_quality','compliance')) NOT NULL,
  unit text CHECK (unit IN ('percent','count','hours','days','usd','ratio')) NOT NULL,
  direction text CHECK (direction IN ('up','down','none')) NOT NULL,
  grain text CHECK (grain IN ('site_period','site','asset_class','priority','asset','part')) NOT NULL,
  compute_key text CHECK (compute_key ~ '^[a-z][a-z0-9_.]{2,59}$') NOT NULL,
  needs_cost boolean DEFAULT false NOT NULL,
  source_note text CHECK (source_note IS NULL OR char_length(btrim(source_note)) BETWEEN 1 AND 500),
  platform_default boolean DEFAULT false NOT NULL,
  retired_at timestamptz,
  retired_by uuid,
  retired_reason text CHECK (retired_reason IS NULL OR char_length(btrim(retired_reason)) BETWEEN 3 AND 500),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.kpi_definition ADD CONSTRAINT pk_kpi_definition PRIMARY KEY (org_id, id);
-- the code is unique per organization and never reused (a retired KPI keeps it)
ALTER TABLE app.kpi_definition ADD CONSTRAINT uq_kpi_definition_code UNIQUE (org_id, code);
-- a money KPI always needs the cost permission
ALTER TABLE app.kpi_definition ADD CONSTRAINT ck_kpi_definition_needs_cost_unit CHECK (unit <> 'usd' OR needs_cost);
-- retired exactly with when, who and why
ALTER TABLE app.kpi_definition ADD CONSTRAINT ck_kpi_definition_retired CHECK (
  (retired_at IS NULL) = (retired_by IS NULL) AND (retired_at IS NULL) = (retired_reason IS NULL));
-- a platform default KPI is never retired (BR-RPT-08)
ALTER TABLE app.kpi_definition ADD CONSTRAINT ck_kpi_definition_platform_default CHECK (NOT platform_default OR retired_at IS NULL);
ALTER TABLE app.kpi_definition ADD CONSTRAINT fk_kpi_definition_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.kpi_definition ADD CONSTRAINT fk_kpi_definition_retired_by FOREIGN KEY (org_id, retired_by) REFERENCES app.app_user (org_id, id);
-- the library filtered by family
CREATE INDEX ix_kpi_definition_family ON app.kpi_definition (org_id, family, code);
CREATE INDEX ix_kpi_definition_retired_by ON app.kpi_definition (org_id, retired_by) WHERE retired_by IS NOT NULL;
ALTER TABLE app.kpi_definition ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.kpi_definition FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.kpi_definition AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.kpi_definition FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.kpi_definition TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.kpi_definition FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.kpi_definition FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.kpi_definition FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.kpi_definition FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'code', 'compute_key', 'family', 'unit', 'platform_default', 'created_at', 'created_by');

-- a retirement is final (WW001, labelled). Fires after tg_immutable_keys (name order).
CREATE FUNCTION app.tg_kpi_definition_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.retired_at IS NOT NULL AND (NEW.retired_at IS DISTINCT FROM OLD.retired_at
       OR NEW.retired_by IS DISTINCT FROM OLD.retired_by OR NEW.retired_reason IS DISTINCT FROM OLD.retired_reason) THEN
    RAISE EXCEPTION 'KPI % is retired; a retirement is final', OLD.code
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_kpi_definition_retired_final';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_kpi_definition_guard BEFORE UPDATE ON app.kpi_definition
  FOR EACH ROW EXECUTE FUNCTION app.tg_kpi_definition_guard();

-- ---------------------------------------------------------------- 2. kpi_definition_version (A4)
CREATE TABLE app.kpi_definition_version (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  kpi_definition_id uuid NOT NULL,
  version_no integer CHECK (version_no >= 1) NOT NULL,
  status text DEFAULT 'draft' CHECK (status IN ('draft','approved','superseded')) NOT NULL,
  parameters jsonb CHECK (jsonb_typeof(parameters) = 'object') NOT NULL,
  formula_text text CHECK (char_length(btrim(formula_text)) BETWEEN 20 AND 2000) NOT NULL,
  inclusion_rules text CHECK (char_length(btrim(inclusion_rules)) BETWEEN 1 AND 2000) NOT NULL,
  time_basis text CHECK (char_length(btrim(time_basis)) BETWEEN 1 AND 500) NOT NULL,
  effective_from date NOT NULL,
  effective_to date,
  change_reason text CHECK (change_reason IS NULL OR char_length(btrim(change_reason)) BETWEEN 5 AND 500),
  citation text CHECK (citation IS NULL OR char_length(btrim(citation)) BETWEEN 1 AND 300),
  approved_by uuid,
  approved_at timestamptz,
  superseded_at timestamptz,
  superseded_reason text CHECK (superseded_reason IS NULL OR superseded_reason IN ('replaced','discarded','rejected')),
  superseded_note text CHECK (superseded_note IS NULL OR char_length(btrim(superseded_note)) BETWEEN 3 AND 500),
  superseded_by_version_id uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.kpi_definition_version ADD CONSTRAINT pk_kpi_definition_version PRIMARY KEY (org_id, id);
ALTER TABLE app.kpi_definition_version ADD CONSTRAINT uq_kpi_version_no UNIQUE (org_id, kpi_definition_id, version_no);
-- the target of the same-KPI composite keys (snapshot version, superseded_by_version_id)
ALTER TABLE app.kpi_definition_version ADD CONSTRAINT uq_kpi_version_kpi UNIQUE (org_id, kpi_definition_id, id);
-- a change from version 2 on carries its reason (422 kpi_change_reason_required)
ALTER TABLE app.kpi_definition_version ADD CONSTRAINT ck_kpi_version_change_reason CHECK (version_no = 1 OR change_reason IS NOT NULL);
-- effective_to closes the window; effective_from - 1 is the empty window of a version replaced before it took effect
ALTER TABLE app.kpi_definition_version ADD CONSTRAINT ck_kpi_version_effective_to CHECK (effective_to IS NULL OR effective_to >= effective_from - 1);
-- approved exactly with who and when; a draft and a discarded or rejected draft were never approved
ALTER TABLE app.kpi_definition_version ADD CONSTRAINT ck_kpi_version_approved CHECK (
  (approved_by IS NULL OR approved_at IS NOT NULL)
  AND (status = 'approved' OR superseded_reason IS NOT DISTINCT FROM 'replaced') = (approved_at IS NOT NULL));
-- from version 2 an approval names its approver (the seeded version 1 is approved at seeding, by no person)
ALTER TABLE app.kpi_definition_version ADD CONSTRAINT ck_kpi_version_approver CHECK (approved_at IS NULL OR approved_by IS NOT NULL OR version_no = 1);
-- the approver is never the drafter (409 kpi_self_approval)
ALTER TABLE app.kpi_definition_version ADD CONSTRAINT ck_kpi_version_separate_approver CHECK (approved_by IS NULL OR approved_by <> created_by);
-- superseded exactly with when and why
ALTER TABLE app.kpi_definition_version ADD CONSTRAINT ck_kpi_version_superseded CHECK (
  (status = 'superseded') = (superseded_at IS NOT NULL) AND (superseded_at IS NULL) = (superseded_reason IS NULL));
-- the reject or withdraw reason: only on a superseded version, required when it was discarded or rejected
ALTER TABLE app.kpi_definition_version ADD CONSTRAINT ck_kpi_version_superseded_note CHECK (
  (superseded_note IS NULL OR superseded_reason IS NOT NULL)
  AND (superseded_reason IS NULL OR superseded_reason = 'replaced' OR superseded_note IS NOT NULL));
-- only a replaced version names its replacement, never itself
ALTER TABLE app.kpi_definition_version ADD CONSTRAINT ck_kpi_version_superseded_by CHECK (
  superseded_by_version_id IS NULL OR (superseded_reason IS NOT DISTINCT FROM 'replaced' AND superseded_by_version_id <> id));
ALTER TABLE app.kpi_definition_version ADD CONSTRAINT fk_kpi_definition_version_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.kpi_definition_version ADD CONSTRAINT fk_kpi_definition_version_kpi_definition_id FOREIGN KEY (org_id, kpi_definition_id) REFERENCES app.kpi_definition (org_id, id);
ALTER TABLE app.kpi_definition_version ADD CONSTRAINT fk_kpi_definition_version_approved_by FOREIGN KEY (org_id, approved_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.kpi_definition_version ADD CONSTRAINT fk_kpi_definition_version_superseded_by_version_id FOREIGN KEY (org_id, kpi_definition_id, superseded_by_version_id) REFERENCES app.kpi_definition_version (org_id, kpi_definition_id, id);
-- one draft per KPI (409 kpi_draft_exists)
CREATE UNIQUE INDEX ux_kpi_version_one_draft ON app.kpi_definition_version (org_id, kpi_definition_id) WHERE status = 'draft';
-- one approved version per KPI and effective date
CREATE UNIQUE INDEX ux_kpi_version_effective ON app.kpi_definition_version (org_id, kpi_definition_id, effective_from) WHERE status = 'approved';
-- the version in force on a date (K282: approved, or replaced with its effective_to bound)
CREATE INDEX ix_kpi_version_in_force ON app.kpi_definition_version (org_id, kpi_definition_id, effective_from DESC)
  WHERE status = 'approved' OR superseded_reason = 'replaced';
-- pending drafts across the library (the approver's list)
CREATE INDEX ix_kpi_version_draft ON app.kpi_definition_version (org_id, created_at DESC) WHERE status = 'draft';
CREATE INDEX ix_kpi_definition_version_approved_by ON app.kpi_definition_version (org_id, approved_by) WHERE approved_by IS NOT NULL;
CREATE INDEX ix_kpi_definition_version_superseded_by ON app.kpi_definition_version (org_id, kpi_definition_id, superseded_by_version_id) WHERE superseded_by_version_id IS NOT NULL;
ALTER TABLE app.kpi_definition_version ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.kpi_definition_version FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.kpi_definition_version AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.kpi_definition_version FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.kpi_definition_version TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.kpi_definition_version FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.kpi_definition_version FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.kpi_definition_version FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.kpi_definition_version FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'kpi_definition_id', 'version_no', 'parameters', 'formula_text', 'inclusion_rules', 'time_basis', 'effective_from',
  'change_reason', 'citation', 'created_at', 'created_by');

-- A4: the parameters never change; only the guarded status moves do (WW001, labelled). Fires after tg_immutable_keys (name
-- order), so a changed immutable column is reported as WW003 first.
CREATE FUNCTION app.tg_kpi_version_guard() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  base_cols text[] := ARRAY['row_version','updated_at','updated_by'];
  move_cols text[];
BEGIN
  IF TG_OP = 'INSERT' THEN
    IF NOT (NEW.status = 'draft' OR (NEW.status = 'approved' AND NEW.version_no = 1)) THEN
      RAISE EXCEPTION 'KPI version %: a new version is saved as a draft', NEW.version_no
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_kpi_version_insert';
    END IF;
    RETURN NEW;
  END IF;
  IF OLD.status = 'superseded' THEN
    IF (to_jsonb(NEW) - base_cols) IS DISTINCT FROM (to_jsonb(OLD) - base_cols) THEN
      RAISE EXCEPTION 'KPI version % is superseded and never changes', OLD.version_no
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_kpi_version_final';
    END IF;
    RETURN NEW;
  END IF;
  IF OLD.effective_to IS NOT NULL AND NEW.effective_to IS DISTINCT FROM OLD.effective_to THEN
    RAISE EXCEPTION 'KPI version %: effective_to is set once', OLD.version_no
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_kpi_version_effective_to_once';
  END IF;
  IF OLD.status = 'draft' AND NEW.status = 'approved' THEN
    IF NEW.approved_by IS NULL OR NEW.approved_at IS NULL THEN
      RAISE EXCEPTION 'KPI version %: an approval names its approver', OLD.version_no
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_kpi_version_transition';
    END IF;
    move_cols := ARRAY['status','approved_by','approved_at'];
  ELSIF OLD.status = 'draft' AND NEW.status = 'superseded' THEN
    IF NEW.superseded_reason NOT IN ('discarded','rejected') THEN
      RAISE EXCEPTION 'KPI version %: a draft is discarded or rejected, never replaced', OLD.version_no
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_kpi_version_transition';
    END IF;
    move_cols := ARRAY['status','superseded_at','superseded_reason','superseded_note'];
  ELSIF OLD.status = 'approved' AND NEW.status = 'superseded' THEN
    IF NEW.superseded_reason <> 'replaced' THEN
      RAISE EXCEPTION 'KPI version %: an approved version is only replaced', OLD.version_no
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_kpi_version_transition';
    END IF;
    move_cols := ARRAY['status','superseded_at','superseded_reason','superseded_note','superseded_by_version_id','effective_to'];
  ELSIF OLD.status = 'approved' AND NEW.status = 'approved' THEN
    move_cols := ARRAY['effective_to'];
  ELSIF OLD.status = NEW.status THEN
    move_cols := ARRAY[]::text[];
  ELSE
    RAISE EXCEPTION 'KPI version %: % to % is not allowed', OLD.version_no, OLD.status, NEW.status
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_kpi_version_transition';
  END IF;
  IF (to_jsonb(NEW) - (base_cols || move_cols)) IS DISTINCT FROM (to_jsonb(OLD) - (base_cols || move_cols)) THEN
    RAISE EXCEPTION 'KPI version %: only the status move may change this version', OLD.version_no
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_kpi_version_final';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_kpi_version_guard BEFORE INSERT OR UPDATE ON app.kpi_definition_version
  FOR EACH ROW EXECUTE FUNCTION app.tg_kpi_version_guard();

-- ---------------------------------------------------------------- 3. kpi_target (C-14, F-20)
CREATE TABLE app.kpi_target (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  kpi_definition_id uuid NOT NULL,
  site_id uuid,
  value numeric(18,4) CHECK (value >= 0) NOT NULL,
  direction text CHECK (direction IN ('higher_is_better','lower_is_better')) NOT NULL,
  effective_from date NOT NULL,
  effective_to date,
  note text CHECK (note IS NULL OR char_length(btrim(note)) BETWEEN 1 AND 300),
  set_by uuid NOT NULL,
  set_at timestamptz DEFAULT now() NOT NULL,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.kpi_target ADD CONSTRAINT pk_kpi_target PRIMARY KEY (org_id, id);
-- effective_from - 1 is the empty window of a target replaced on the day it was set
ALTER TABLE app.kpi_target ADD CONSTRAINT ck_kpi_target_effective_to CHECK (effective_to IS NULL OR effective_to >= effective_from - 1);
ALTER TABLE app.kpi_target ADD CONSTRAINT fk_kpi_target_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.kpi_target ADD CONSTRAINT fk_kpi_target_kpi_definition_id FOREIGN KEY (org_id, kpi_definition_id) REFERENCES app.kpi_definition (org_id, id);
ALTER TABLE app.kpi_target ADD CONSTRAINT fk_kpi_target_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.kpi_target ADD CONSTRAINT fk_kpi_target_set_by FOREIGN KEY (org_id, set_by) REFERENCES app.app_user (org_id, id);
-- one open target per KPI and scope (the org-wide target, a null site, counted once)
CREATE UNIQUE INDEX ux_kpi_target_open ON app.kpi_target (org_id, kpi_definition_id, coalesce(site_id, '00000000-0000-0000-0000-000000000000'::uuid))
  WHERE effective_to IS NULL;
-- the target in force on a date and the history
CREATE INDEX ix_kpi_target_in_force ON app.kpi_target (org_id, kpi_definition_id, site_id, effective_from DESC);
CREATE INDEX ix_kpi_target_site_id ON app.kpi_target (org_id, site_id) WHERE site_id IS NOT NULL;
CREATE INDEX ix_kpi_target_set_by ON app.kpi_target (org_id, set_by);
ALTER TABLE app.kpi_target ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.kpi_target FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.kpi_target AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.kpi_target FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.kpi_target TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.kpi_target FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.kpi_target FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.kpi_target FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.kpi_target FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'kpi_definition_id', 'site_id', 'value', 'direction', 'effective_from', 'note', 'set_by', 'set_at', 'created_at', 'created_by');

-- a target is never edited: only effective_to is set, once (WW001, labelled). Fires after tg_immutable_keys (name order).
CREATE FUNCTION app.tg_kpi_target_guard() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE keep_cols text[] := ARRAY['row_version','updated_at','updated_by','effective_to'];
BEGIN
  IF (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols) THEN
    RAISE EXCEPTION 'KPI target %: a target is never edited; set a new one', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_kpi_target_final';
  END IF;
  IF OLD.effective_to IS NOT NULL AND NEW.effective_to IS DISTINCT FROM OLD.effective_to THEN
    RAISE EXCEPTION 'KPI target %: effective_to is set once', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_kpi_target_effective_to_once';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_kpi_target_guard BEFORE UPDATE ON app.kpi_target
  FOR EACH ROW EXECUTE FUNCTION app.tg_kpi_target_guard();

-- ---------------------------------------------------------------- 4. kpi_snapshot (A3, K281; append-only)
CREATE TABLE app.kpi_snapshot (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  kpi_definition_id uuid NOT NULL,
  kpi_definition_version_id uuid NOT NULL,
  scope_kind text CHECK (scope_kind IN ('site','all')) NOT NULL,
  site_id uuid,
  period_kind text CHECK (period_kind IN ('day','week','month')) NOT NULL,
  period_start date NOT NULL,
  period_end date NOT NULL,
  numerator numeric(18,4),
  denominator numeric(18,4),
  value numeric(18,4),
  reason_code text CHECK (reason_code IS NULL OR reason_code IN ('not_available','not_set_up','no_data','restricted')),
  excluded jsonb DEFAULT '{}'::jsonb CHECK (jsonb_typeof(excluded) = 'object') NOT NULL,
  excluded_count integer DEFAULT 0 CHECK (excluded_count >= 0) NOT NULL,
  not_available_count integer DEFAULT 0 CHECK (not_available_count >= 0) NOT NULL,
  computed_at timestamptz DEFAULT now() NOT NULL,
  compute_reason text CHECK (compute_reason IS NULL OR char_length(btrim(compute_reason)) BETWEEN 5 AND 300),
  supersedes_id uuid,
  job_run_id uuid,
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL
);
ALTER TABLE app.kpi_snapshot ADD CONSTRAINT pk_kpi_snapshot PRIMARY KEY (org_id, id);
-- a site row names its site; the all-sites row names none
ALTER TABLE app.kpi_snapshot ADD CONSTRAINT ck_kpi_snapshot_scope CHECK ((scope_kind = 'all') = (site_id IS NULL));
ALTER TABLE app.kpi_snapshot ADD CONSTRAINT ck_kpi_snapshot_period CHECK (period_end >= period_start);
-- a value, or the reason there is none (never a zero standing in for "not available")
ALTER TABLE app.kpi_snapshot ADD CONSTRAINT ck_kpi_snapshot_value CHECK ((value IS NULL) = (reason_code IS NOT NULL));
-- a recompute says why
ALTER TABLE app.kpi_snapshot ADD CONSTRAINT ck_kpi_snapshot_compute_reason CHECK (supersedes_id IS NULL OR compute_reason IS NOT NULL);
ALTER TABLE app.kpi_snapshot ADD CONSTRAINT ck_kpi_snapshot_supersedes_self CHECK (supersedes_id IS NULL OR supersedes_id <> id);
ALTER TABLE app.kpi_snapshot ADD CONSTRAINT fk_kpi_snapshot_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.kpi_snapshot ADD CONSTRAINT fk_kpi_snapshot_kpi_definition_id FOREIGN KEY (org_id, kpi_definition_id) REFERENCES app.kpi_definition (org_id, id);
-- the version belongs to the same KPI
ALTER TABLE app.kpi_snapshot ADD CONSTRAINT fk_kpi_snapshot_kpi_definition_version_id FOREIGN KEY (org_id, kpi_definition_id, kpi_definition_version_id) REFERENCES app.kpi_definition_version (org_id, kpi_definition_id, id);
ALTER TABLE app.kpi_snapshot ADD CONSTRAINT fk_kpi_snapshot_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.kpi_snapshot ADD CONSTRAINT fk_kpi_snapshot_supersedes_id FOREIGN KEY (org_id, supersedes_id) REFERENCES app.kpi_snapshot (org_id, id);
-- a row is superseded at most once, so "current" (the row no other row supersedes) is one row per key
CREATE UNIQUE INDEX ux_kpi_snapshot_supersedes ON app.kpi_snapshot (org_id, supersedes_id) WHERE supersedes_id IS NOT NULL;
-- one first row per KPI, scope, site, period kind and period start (a unique violation in the job = already computed)
CREATE UNIQUE INDEX ux_kpi_snapshot_first ON app.kpi_snapshot (org_id, kpi_definition_id, scope_kind,
  coalesce(site_id, '00000000-0000-0000-0000-000000000000'::uuid), period_kind, period_start) WHERE supersedes_id IS NULL;
-- the trend of a KPI for a scope
CREATE INDEX ix_kpi_snapshot_trend ON app.kpi_snapshot (org_id, kpi_definition_id, period_kind, scope_kind, site_id, period_start DESC);
CREATE INDEX ix_kpi_snapshot_computed ON app.kpi_snapshot (org_id, computed_at);
CREATE INDEX ix_kpi_snapshot_kpi_definition_version_id ON app.kpi_snapshot (org_id, kpi_definition_id, kpi_definition_version_id);
CREATE INDEX ix_kpi_snapshot_site_id ON app.kpi_snapshot (org_id, site_id) WHERE site_id IS NOT NULL;
ALTER TABLE app.kpi_snapshot ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.kpi_snapshot FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.kpi_snapshot AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.kpi_snapshot FROM PUBLIC;
GRANT SELECT, INSERT ON app.kpi_snapshot TO ww_app;
CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app.kpi_snapshot FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_update();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.kpi_snapshot FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.kpi_snapshot FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();

-- a recompute supersedes a snapshot of the same KPI, scope, site, period kind and period (WW001, labelled; a missing row is
-- the key's error, 23503)
CREATE FUNCTION app.tg_kpi_snapshot_rules() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE same_key boolean;
BEGIN
  IF NEW.supersedes_id IS NOT NULL THEN
    SELECT s.kpi_definition_id = NEW.kpi_definition_id AND s.scope_kind = NEW.scope_kind
           AND s.site_id IS NOT DISTINCT FROM NEW.site_id AND s.period_kind = NEW.period_kind
           AND s.period_start = NEW.period_start AND s.period_end = NEW.period_end
      INTO same_key
      FROM app.kpi_snapshot s WHERE s.org_id = NEW.org_id AND s.id = NEW.supersedes_id;
    IF FOUND AND NOT same_key THEN
      RAISE EXCEPTION 'KPI snapshot %: a recompute supersedes a snapshot of the same KPI, scope and period', NEW.id
        USING ERRCODE = 'WW001', CONSTRAINT = 'ck_kpi_snapshot_supersedes_key';
    END IF;
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_kpi_snapshot_rules BEFORE INSERT ON app.kpi_snapshot
  FOR EACH ROW EXECUTE FUNCTION app.tg_kpi_snapshot_rules();
