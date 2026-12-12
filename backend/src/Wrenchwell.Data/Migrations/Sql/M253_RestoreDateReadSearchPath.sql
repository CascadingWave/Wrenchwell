-- M253 (Run 14 round R7 Gate 4 regression fix, the restore date read of M242; REF-38-AC4; Addendum RC16; Run 7 CO-R7-15 AC8). Relaxing
-- nothing, tightening one function setting: M001-M130 and M200-M252 are not edited (M242 stays frozen). No new table, no data change, no
-- grant change.
-- platform.latest_restore_at(timestamptz) (M242, LANGUAGE sql STABLE STRICT SECURITY DEFINER, owner ww_owner) pinned its search_path to
-- pg_catalog, platform without a trailing pg_temp. Every SECURITY DEFINER function of the installation ends its search_path with pg_temp
-- (CO-R7-15 AC8): otherwise a caller's temporary schema is searched first implicitly and a temporary object could shadow a name the
-- definer body resolves. The search path is restated as pg_catalog, platform, pg_temp; the body, the owner, the volatility and the
-- EXECUTE grants (ww_app only, PUBLIC revoked) are unchanged.
-- Locks: ALTER FUNCTION is a catalog change (a short lock on the function only).

ALTER FUNCTION platform.latest_restore_at(timestamptz) SET search_path = pg_catalog, platform, pg_temp;
