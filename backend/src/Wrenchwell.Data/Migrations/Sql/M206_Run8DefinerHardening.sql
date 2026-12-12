-- M206 (Run 8, register row K8-74: defect found by Run 7's real-schema guards R2bDeleteGrantTests CO_R7_15_AC5 and AC8
-- on the merged tree; tenant isolation and retention, Tier-1 class). Additive only: M200-M205 are not edited. Data-free:
-- no row is written, rewritten or deleted. No table is created; two purge bodies gain an org filter (section 3).
-- 1. Three M201 ww_owner policies carried no calling-organization scope, so an owner-run purge in one organization's
--    tenant transaction could reach ANOTHER organization's finished sync runs and retired-device sync state at the first
--    organization's retention (retention is per-organization rule data). Each is dropped and re-created with the SAME
--    command, role and predicate plus the policy's own table's org_id = app.org_id (the K8-16 / R1a-1 rule that
--    ww_owner_token_purge (M200) and ww_owner_registration_purge (M203) already follow). With no tenant context
--    (app.org_id unset or empty) each matches no row: fail closed.
--    - app.mobile_sync_run   ww_owner_run_purge            FOR ALL    TO ww_owner, WITH CHECK (false)
--    - app.mobile_sync_state ww_owner_state_purge          FOR ALL    TO ww_owner, WITH CHECK (false)
--    - app.mobile_device     ww_owner_retired_device_read  FOR SELECT TO ww_owner
-- 2. Three Run 8 SECURITY DEFINER functions pinned search_path = pg_catalog, app with no pg_temp last (the hijack class
--    Run 7 closed for its own definers in M077): ALTER FUNCTION ... SET search_path = pg_catalog, app, pg_temp, the M203
--    form. The purge functions keep working for the calling organization: they run as the owner inside
--    the organization's own tenant transaction (IUnitOfWork.RunAsync sets app.org_id transaction-locally; a SECURITY
--    DEFINER call does not reset it), and FORCE RLS binds the owner to these policies.
-- Locks: DROP/CREATE POLICY take a brief ACCESS EXCLUSIVE lock on each of the three tables (catalog only, no rewrite);
-- ALTER FUNCTION takes no table lock. The DROP and CREATE of each policy run in the migration's one transaction, so no
-- window exists in which the owner's reach is wider or the purge path is missing.

-- ---------------------------------------------------------------- 1. owner policies name the calling organization
DROP POLICY ww_owner_run_purge ON app.mobile_sync_run;
CREATE POLICY ww_owner_run_purge ON app.mobile_sync_run AS PERMISSIVE FOR ALL TO ww_owner
  USING (finished_at IS NOT NULL
         AND org_id = NULLIF(current_setting('app.org_id', true), '')::uuid) WITH CHECK (false);

DROP POLICY ww_owner_state_purge ON app.mobile_sync_state;
CREATE POLICY ww_owner_state_purge ON app.mobile_sync_state AS PERMISSIVE FOR ALL TO ww_owner
  USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid
         AND EXISTS (SELECT 1 FROM app.mobile_device d WHERE d.org_id = mobile_sync_state.org_id AND d.id = mobile_sync_state.device_id AND d.status IN ('revoked', 'wiped')))
  WITH CHECK (false);

DROP POLICY ww_owner_retired_device_read ON app.mobile_device;
CREATE POLICY ww_owner_retired_device_read ON app.mobile_device AS PERMISSIVE FOR SELECT TO ww_owner
  USING (status IN ('revoked', 'wiped')
         AND org_id = NULLIF(current_setting('app.org_id', true), '')::uuid);

-- ---------------------------------------------------------------- 2. definer search_path ends with pg_temp
ALTER FUNCTION app.purge_mobile_refresh_tokens(integer) SET search_path = pg_catalog, app, pg_temp;
-- ---------------------------------------------------------------- 3. defence in depth: the two sync purges filter the
-- calling organization in their own DELETE as well (the M200/M203 purge form), so isolation never rests on one layer.
-- CREATE OR REPLACE keeps the owner, the REVOKE FROM PUBLIC and the GRANT EXECUTE TO ww_app; the signature is unchanged.
CREATE OR REPLACE FUNCTION app.purge_mobile_sync_runs(p_retention_days integer) RETURNS integer
  LANGUAGE sql SECURITY DEFINER SET search_path = pg_catalog, app, pg_temp AS $$
  WITH gone AS (
    DELETE FROM app.mobile_sync_run r
    WHERE r.org_id = NULLIF(current_setting('app.org_id', true), '')::uuid
      AND r.finished_at IS NOT NULL AND r.started_at < now() - make_interval(days => GREATEST(p_retention_days, 1))
    RETURNING 1)
  SELECT count(*)::integer FROM gone
$$;

CREATE OR REPLACE FUNCTION app.purge_mobile_sync_state(p_retirement_days integer) RETURNS integer
  LANGUAGE sql SECURITY DEFINER SET search_path = pg_catalog, app, pg_temp AS $$
  WITH gone AS (
    DELETE FROM app.mobile_sync_state s
    WHERE s.org_id = NULLIF(current_setting('app.org_id', true), '')::uuid
      AND EXISTS (
      SELECT 1 FROM app.mobile_device d
      WHERE d.org_id = s.org_id AND d.id = s.device_id AND d.status IN ('revoked', 'wiped')
        AND COALESCE(d.revoked_at, d.wipe_requested_at, d.updated_at) < now() - make_interval(days => GREATEST(p_retirement_days, 1)))
    RETURNING 1)
  SELECT count(*)::integer FROM gone
$$;
