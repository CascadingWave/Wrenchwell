-- M074 (Run 6 Gate 4, Compliance/Security Engineer fix loop: CSE-R6-04, CSE-R6-16, CSE-R6-24 and CSE-R6-26; cse_r6_report.md and the
-- Orchestrator rulings). Additive only: M001-M073 are not edited (M069 and M072 are read, never changed). Nothing is deleted and no
-- existing row value is rewritten except the three rules.record_type purge flags of section 3.
-- 1. app.report_delivery.site_ids and prices_included (CSE-R6-04): the delivery-time site set of a delivered CSV (the sites whose
--    rows the file holds) and whether purchasing price columns were in it. Opening the stored file re-checks the recipient's
--    CURRENT scope: the file is 404 when cost or prices were included and the recipient no longer sees them, or when the current
--    site set is not a superset of site_ids. Both nullable / defaulted: rows written before M074 hold NULL site_ids (the service
--    then requires the current scope to cover every site of the organization) and prices_included false. The table stays
--    append-only (tg_reject_update); new rows carry the values at the insert.
-- 2. reporting.bi_kpi_cost_free (CSE-R6-16): answers only for the organization registered to the CALLING BI role. The function
--    becomes SECURITY INVOKER (so current_user is still the BI role) and hands current_user to the new SECURITY DEFINER lookup
--    reporting.bi_kpi_cost_free_for(name, uuid, uuid), which answers false unless the organization is the one
--    reporting.bi_org_for_role gives that role (the same session-membership guard: a session can name only its own role or a
--    role it is a member of, so one BI login cannot ask as another). ww_owner_bi_lookup is narrowed from "any ww_reporting
--    session" to the organizations registered to a role the session may act as (an unregistered session sees no row).
-- 3. rules.record_type report_delivery, webhook_event, webhook_delivery_log (CSE-R6-24, RS9, K323): purge_supported false until
--    an owner-run purge path exists (the tables have no DELETE grant), so creating a purge policy for them answers 422. The seed
--    (system-seed.json record_types) carries false as well, so a fresh database registers them the same way.
-- 4. app.kpi_definition.needs_cost (CSE-R6-26): may only move false -> true at the database (WW003, labelled
--    ck_kpi_definition_needs_cost_one_way). app.tg_kpi_definition_guard is replaced additively with CREATE OR REPLACE (the M069
--    body, unchanged, plus the rule); the seeding and upgrade paths only insert definitions and never write needs_cost again.
-- Locks: ADD COLUMN of a nullable column without a default, and a constant default (catalog-only since PostgreSQL 11), take a
-- brief ACCESS EXCLUSIVE lock on app.report_delivery with no scan or rewrite; CREATE OR REPLACE FUNCTION, CREATE FUNCTION and
-- ALTER POLICY take no long table lock; the record_type UPDATE touches three rows of a small installation table.

-- ---------------------------------------------------------------- 1. report_delivery delivery-time scope (CSE-R6-04)
ALTER TABLE app.report_delivery ADD COLUMN site_ids uuid[];
ALTER TABLE app.report_delivery ADD COLUMN prices_included boolean DEFAULT false NOT NULL;
-- at most the sites of one organization, no null element (new rows only; old rows hold NULL)
ALTER TABLE app.report_delivery ADD CONSTRAINT ck_report_delivery_site_ids CHECK (
  site_ids IS NULL OR (cardinality(site_ids) <= 10000 AND array_position(site_ids, NULL) IS NULL));

-- ---------------------------------------------------------------- 2. bi_kpi_cost_free answers for the caller's own organization (CSE-R6-16)
-- the lookup as the owner: false unless p_org_id is the organization registered to p_role, and p_role is the session's own role or
-- a role the session is a member of (reporting.bi_org_for_role applies that guard)
CREATE FUNCTION reporting.bi_kpi_cost_free_for(p_role name, p_org_id uuid, p_kpi_definition_id uuid) RETURNS boolean LANGUAGE sql STABLE SECURITY DEFINER
  SET search_path = pg_catalog, pg_temp AS $$
  SELECT p_org_id IS NOT NULL AND p_org_id = reporting.bi_org_for_role(p_role)
     AND EXISTS (SELECT 1 FROM app.kpi_definition d WHERE d.org_id = p_org_id AND d.id = p_kpi_definition_id AND NOT d.needs_cost)
$$;
REVOKE ALL ON FUNCTION reporting.bi_kpi_cost_free_for(name, uuid, uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION reporting.bi_kpi_cost_free_for(name, uuid, uuid) TO ww_reporting;

-- the public signature is unchanged (the kpi_snapshot policy ww_bi_read calls it); it now runs as the caller, so current_user is
-- the BI role, and asks the owner lookup for that role only
CREATE OR REPLACE FUNCTION reporting.bi_kpi_cost_free(p_org_id uuid, p_kpi_definition_id uuid) RETURNS boolean LANGUAGE sql STABLE SECURITY INVOKER
  SET search_path = pg_catalog, pg_temp AS $$
  SELECT reporting.bi_kpi_cost_free_for(current_user, p_org_id, p_kpi_definition_id)
$$;

-- the owner policy: only the organizations registered to a role the session may act as (an unregistered session sees no row)
ALTER POLICY ww_owner_bi_lookup ON app.kpi_definition USING (
  pg_catalog.pg_has_role(session_user, 'ww_reporting', 'MEMBER')
  AND org_id IN (SELECT b.org_id FROM reporting.bi_login b JOIN pg_catalog.pg_roles r ON r.oid = b.role_oid
                 WHERE b.revoked_at IS NULL AND (r.rolname = session_user OR pg_catalog.pg_has_role(session_user, r.oid, 'MEMBER'))));

-- ---------------------------------------------------------------- 3. no purge without a DELETE path (CSE-R6-24)
UPDATE rules.record_type SET purge_supported = false, updated_at = now()
WHERE code IN ('report_delivery', 'webhook_event', 'webhook_delivery_log') AND purge_supported;

-- ---------------------------------------------------------------- 4. kpi_definition.needs_cost one way (CSE-R6-26)
-- the M069 rule (a retirement is final, WW001) plus: needs_cost never moves true -> false (WW003). Fires after tg_immutable_keys.
CREATE OR REPLACE FUNCTION app.tg_kpi_definition_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF OLD.retired_at IS NOT NULL AND (NEW.retired_at IS DISTINCT FROM OLD.retired_at
       OR NEW.retired_by IS DISTINCT FROM OLD.retired_by OR NEW.retired_reason IS DISTINCT FROM OLD.retired_reason) THEN
    RAISE EXCEPTION 'KPI % is retired; a retirement is final', OLD.code
      USING ERRCODE = 'WW001', CONSTRAINT = 'ck_kpi_definition_retired_final';
  END IF;
  IF OLD.needs_cost AND NOT NEW.needs_cost THEN
    RAISE EXCEPTION 'KPI %: needs_cost may be set, never cleared', OLD.code
      USING ERRCODE = 'WW003', CONSTRAINT = 'ck_kpi_definition_needs_cost_one_way';
  END IF;
  RETURN NEW;
END $$;
