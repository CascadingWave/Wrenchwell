-- M070 (Run 6 round R2, KPI sets: RPT-27 budgets, RPT-10 MTBF failure count, RPT-18 data-quality facts; Functional Spec
-- Reporting v1; Run 6 Architecture Addendum D5, D7, D15, D21, D22; R2 build contract sections 0, 2, 3).
-- Additive only: M001-M069 are not edited. Nothing is deleted and no existing value is rewritten. The new table follows D22
-- exactly as M069: composite primary key (org_id, id), UUIDv7 id, every foreign key carries org_id, RLS ENABLE + FORCE with
-- ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no DELETE grant (tg_reject_delete, WW002), tg_reject_truncate,
-- tg_immutable_keys (WW003), an index on every foreign key. Rule errors of the guard trigger are WW001 with the constraint label.
-- 1. app.report_budget (RPT-27; retained, retire only): an administrator's budget for one site, one site-local month
--    (period_start = the first day of the month, ck_report_budget_period_first_of_month) and one category labor | parts |
--    other ("total" is derived, never stored), optionally for one asset class (asset_class_id null = the site line).
--    amount_usd numeric(14,2) >= 0 (USD cents; a third decimal is refused by the service, 422, because numeric(14,2) would
--    round it). note 1 to 500; set_by (the person) and set_at. Retired exactly with when, who and why
--    (ck_report_budget_retired). One live row per site, month, category and class (ux_report_budget_live, the null class
--    counted once; 409 on a duplicate). A change is "retire the previous row + insert the new one" in one unit of work: retire
--    FIRST (the live unique index is not deferrable). tg_report_budget_guard (after tg_immutable_keys): only the retirement
--    columns change (WW001 ck_report_budget_final), once: a retired row never changes again (WW001
--    ck_report_budget_retired_final). site_id, period_start, category, asset_class_id, amount_usd, note, set_by, set_at,
--    created_at and created_by immutable (WW003). Grants SELECT, INSERT, UPDATE.
-- 2. app.kpi_snapshot (append-only, M069): failure_count (the MTBF failure count of RPT-10; null for every other KPI,
--    ck_kpi_snapshot_failure_count >= 0) and breakdown (a JSON object: per-kind open counts of dq_open_count (RPT-18) and the
--    per-category budget and actual of cost_budget_variance (RPT-27), kept as computed so a later budget edit never restates
--    a stored snapshot; ck_kpi_snapshot_breakdown). Both nullable, no default: existing rows keep null, nothing is rewritten.
-- 3. reporting.v_data_quality_facts (RPT-18; security_invoker, so the caller's RLS applies): the open and acknowledged
--    data-quality items (resolved are left out) with the site derived from the subject asset (asset location to the nearest
--    site ancestor in app.location_closure; null for a non-asset subject or an asset with no site), the site's time zone
--    (the organization default zone when there is no site) and the site-local date of detected_at. The age (today minus that
--    date) is computed by the service against its clock. The detail JSON is NOT exposed (it can hold tags and ids).
-- Locks: one new, empty table; kpi_snapshot gains two nullable columns without a default (catalog-only) and two CHECKs that
-- scan the table once (small: nightly snapshots since R1).

-- ---------------------------------------------------------------- 1. report_budget (RPT-27)
CREATE TABLE app.report_budget (
  org_id uuid NOT NULL,
  id uuid CHECK (uuid_extract_version(id) = 7) NOT NULL,
  site_id uuid NOT NULL,
  period_start date NOT NULL,
  category text CHECK (category IN ('labor','parts','other')) NOT NULL,
  asset_class_id uuid,
  amount_usd numeric(14,2) CHECK (amount_usd >= 0) NOT NULL,
  note text CHECK (note IS NULL OR char_length(btrim(note)) BETWEEN 1 AND 500),
  set_by uuid NOT NULL,
  set_at timestamptz DEFAULT now() NOT NULL,
  retired_at timestamptz,
  retired_by uuid,
  retired_reason text CHECK (retired_reason IS NULL OR char_length(btrim(retired_reason)) BETWEEN 3 AND 500),
  created_at timestamptz DEFAULT now() NOT NULL,
  created_by uuid NOT NULL,
  updated_at timestamptz DEFAULT now() NOT NULL,
  updated_by uuid NOT NULL,
  row_version integer DEFAULT 1 CHECK (row_version >= 1) NOT NULL
);
ALTER TABLE app.report_budget ADD CONSTRAINT pk_report_budget PRIMARY KEY (org_id, id);
-- a budget month is a site-local calendar month, stored as its first day (422 budget_period_invalid)
ALTER TABLE app.report_budget ADD CONSTRAINT ck_report_budget_period_first_of_month CHECK (extract(day FROM period_start) = 1);
-- retired exactly with when, who and why
ALTER TABLE app.report_budget ADD CONSTRAINT ck_report_budget_retired CHECK (
  (retired_at IS NULL) = (retired_by IS NULL) AND (retired_at IS NULL) = (retired_reason IS NULL));
ALTER TABLE app.report_budget ADD CONSTRAINT fk_report_budget_org_id FOREIGN KEY (org_id) REFERENCES platform.organization (id);
ALTER TABLE app.report_budget ADD CONSTRAINT fk_report_budget_site_id FOREIGN KEY (org_id, site_id) REFERENCES app.site (org_id, id);
ALTER TABLE app.report_budget ADD CONSTRAINT fk_report_budget_asset_class_id FOREIGN KEY (org_id, asset_class_id) REFERENCES app.asset_class (org_id, id);
ALTER TABLE app.report_budget ADD CONSTRAINT fk_report_budget_set_by FOREIGN KEY (org_id, set_by) REFERENCES app.app_user (org_id, id);
ALTER TABLE app.report_budget ADD CONSTRAINT fk_report_budget_retired_by FOREIGN KEY (org_id, retired_by) REFERENCES app.app_user (org_id, id);
-- one live row per site, month, category and asset class (the site line, a null class, counted once; 409 on a duplicate)
CREATE UNIQUE INDEX ux_report_budget_live ON app.report_budget (org_id, site_id, period_start, category,
  coalesce(asset_class_id, '00000000-0000-0000-0000-000000000000'::uuid)) WHERE retired_at IS NULL;
-- the budgets of a site over a range of months (list, budget vs actual, annual roll-up); also the site_id key's index
CREATE INDEX ix_report_budget_site_period ON app.report_budget (org_id, site_id, period_start, category);
CREATE INDEX ix_report_budget_asset_class_id ON app.report_budget (org_id, asset_class_id) WHERE asset_class_id IS NOT NULL;
CREATE INDEX ix_report_budget_set_by ON app.report_budget (org_id, set_by);
CREATE INDEX ix_report_budget_retired_by ON app.report_budget (org_id, retired_by) WHERE retired_by IS NOT NULL;
ALTER TABLE app.report_budget ENABLE ROW LEVEL SECURITY;
ALTER TABLE app.report_budget FORCE ROW LEVEL SECURITY;
CREATE POLICY ww_tenant_isolation ON app.report_budget AS PERMISSIVE FOR ALL TO ww_app USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);
REVOKE ALL ON app.report_budget FROM PUBLIC;
GRANT SELECT, INSERT, UPDATE ON app.report_budget TO ww_app;
CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app.report_budget FOR EACH ROW EXECUTE FUNCTION platform.tg_bump_row_version();
CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app.report_budget FOR EACH ROW EXECUTE FUNCTION platform.tg_reject_delete();
CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app.report_budget FOR EACH STATEMENT EXECUTE FUNCTION platform.tg_reject_truncate();
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.report_budget FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'site_id', 'period_start', 'category', 'asset_class_id', 'amount_usd', 'note', 'set_by', 'set_at', 'created_at', 'created_by');

-- a budget line is never edited: only the retirement is written, once (WW001, labelled). Fires after tg_immutable_keys (name
-- order), so a changed immutable column is reported as WW003 first.
CREATE FUNCTION app.tg_report_budget_guard() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE keep_cols text[] := ARRAY['row_version','updated_at','updated_by','retired_at','retired_by','retired_reason'];
BEGIN
  IF OLD.retired_at IS NOT NULL AND (to_jsonb(NEW) - ARRAY['row_version','updated_at','updated_by'])
       IS DISTINCT FROM (to_jsonb(OLD) - ARRAY['row_version','updated_at','updated_by']) THEN
    RAISE EXCEPTION 'Budget line % is retired; a retirement is final', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_report_budget_retired_final';
  END IF;
  IF (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols) THEN
    RAISE EXCEPTION 'Budget line %: a budget line is never edited; retire it and set a new one', OLD.id
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_report_budget_final';
  END IF;
  RETURN NEW;
END $$;
CREATE TRIGGER tg_report_budget_guard BEFORE UPDATE ON app.report_budget
  FOR EACH ROW EXECUTE FUNCTION app.tg_report_budget_guard();

-- ---------------------------------------------------------------- 2. kpi_snapshot (append-only; additive columns)
ALTER TABLE app.kpi_snapshot ADD COLUMN failure_count integer;
ALTER TABLE app.kpi_snapshot ADD COLUMN breakdown jsonb;
-- the MTBF failure count (RPT-10) is a count
ALTER TABLE app.kpi_snapshot ADD CONSTRAINT ck_kpi_snapshot_failure_count CHECK (failure_count IS NULL OR failure_count >= 0);
-- the per-kind or per-category figures of the snapshot, kept as computed
ALTER TABLE app.kpi_snapshot ADD CONSTRAINT ck_kpi_snapshot_breakdown CHECK (breakdown IS NULL OR jsonb_typeof(breakdown) = 'object');

-- ---------------------------------------------------------------- 3. v_data_quality_facts (RPT-18)
CREATE VIEW reporting.v_data_quality_facts WITH (security_invoker = true) AS
  SELECT d.org_id, d.id, d.kind, d.subject_type, d.subject_id, d.detected_at, d.detected_by_kind, d.status,
         a.id AS asset_id, st.site_id,
         coalesce(st.time_zone, o.default_time_zone) AS time_zone,
         (d.detected_at AT TIME ZONE coalesce(st.time_zone, o.default_time_zone))::date AS detected_local_date
  FROM app.data_quality_item d
  JOIN platform.organization o ON o.id = d.org_id
  LEFT JOIN app.asset a ON d.subject_type = 'asset' AND a.org_id = d.org_id AND a.id = d.subject_id
  LEFT JOIN LATERAL (SELECT s.id AS site_id, s.time_zone FROM app.location_closure c
                     JOIN app.site s ON s.org_id = c.org_id AND s.id = c.ancestor_id
                     WHERE c.org_id = a.org_id AND c.descendant_id = a.location_id
                     ORDER BY c.depth LIMIT 1) st ON true
  WHERE d.status IN ('open','acknowledged');

REVOKE ALL ON reporting.v_data_quality_facts FROM PUBLIC;
GRANT SELECT ON reporting.v_data_quality_facts TO ww_app;
