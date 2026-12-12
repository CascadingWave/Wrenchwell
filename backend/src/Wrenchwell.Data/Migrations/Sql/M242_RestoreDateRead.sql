-- M242 (Run 14 round R4, the restore date an exceedance detail shows; Functional Spec Refrigerant R4 section 5 (restoreGap); REF-38-AC4;
-- Addendum RR11, RC16). Additive only: M001-M130 and M200-M241 are not edited. No new table, no data change, no grant on a table.
-- platform.backup_restore_record (M002) stays readable by ww_operator only (FORCE RLS, ww_operator_all; ww_app holds no grant). The
-- application needs ONE fact from it: when the latest restore that touched the current organization happened after an instant (the
-- exceedance was created), to show "restored on <date>" (AC4). Rather than granting the table, a narrow read:
-- 1. platform.latest_restore_at(p_after timestamptz) RETURNS timestamptz: the latest coalesce(finished_at, started_at) of a restore
--    (kind 'restore', any outcome: a failed or running restore may still have changed data, so the banner warns on it too) of the
--    CURRENT organization (scope organization, org_id = app.org_id) or of the whole installation (scope installation), strictly after
--    p_after; null when there is none or no organization context is set. The organization is the session's context, never a parameter, so
--    no caller can probe another organization's register. No other column (who performed it, checksum, scope, outcome) is returned.
--    LANGUAGE sql STABLE STRICT SECURITY DEFINER, owner ww_owner (the migration role, as platform.resolve_intake_link M033), search_path
--    pinned to pg_catalog, platform; EXECUTE revoked from PUBLIC and granted to ww_app only.
-- 2. ww_owner_restore_read (FOR SELECT TO ww_owner USING (kind = 'restore')): FORCE row-level security applies to the owner, so the
--    definer function needs a SELECT policy (the M033 ww_owner_resolve precedent); it admits restore rows only, never backups or tests.
-- Locks: CREATE POLICY and CREATE FUNCTION are catalog changes (a short lock on platform.backup_restore_record, a small platform table).

CREATE POLICY ww_owner_restore_read ON platform.backup_restore_record AS PERMISSIVE FOR SELECT TO ww_owner USING (kind = 'restore');

CREATE FUNCTION platform.latest_restore_at(p_after timestamptz) RETURNS timestamptz
  LANGUAGE sql STABLE STRICT SECURITY DEFINER SET search_path = pg_catalog, platform AS $$
  SELECT max(coalesce(r.finished_at, r.started_at))
  FROM platform.backup_restore_record r
  WHERE r.kind = 'restore'
    AND NULLIF(current_setting('app.org_id', true), '') IS NOT NULL
    AND (r.scope = 'installation' OR r.org_id = NULLIF(current_setting('app.org_id', true), '')::uuid)
    AND coalesce(r.finished_at, r.started_at) > p_after
$$;
REVOKE ALL ON FUNCTION platform.latest_restore_at(timestamptz) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION platform.latest_restore_at(timestamptz) TO ww_app;
