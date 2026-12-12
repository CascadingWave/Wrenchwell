-- M249 (Run 14 round R6, the status history backfill; Functional Spec Refrigerant R6 sections 2.1 (M273), 2.3 and 11 risk 2; REF-59,
-- REF-60; Addendum RR23, RC16; open question Q-R6-3). The spec's proposed number M273 is taken as M249 (RC16). Data only: M001-M130 and
-- M200-M248 are not edited; no table, column or constraint changes.
-- HISTORY BEFORE THIS MIGRATION IS RECONSTRUCTED, NOT OBSERVED. For each app.qualification with no history row, the rows below are derived
-- from the qualification as stored today: an as-at read before this migration of a certificate renumbered earlier shows the CURRENT number
-- and issuer (disclosed; Q-R6-3, spec 11 risk 2). Every row written here is change_kind backfilled, recorded_by null (the database's
-- reconstruction, not a person's act), recorded_at the migration instant (DB clock), created_by and updated_by the reserved system actor.
-- 1. One backfilled row, status valid, per qualification (stored valid, expired or revoked all start valid: expiry is computed from
--    expires_on), effective_on = issued_on, else the created_at date in the holder's primary site zone (UTC when the person has no primary
--    site; a disclosed fork: spec 2.3 says "created_at site date" without naming the site), certificate_number, issuer, issued_on and
--    expires_on as stored now.
-- 2. For a stored revoked qualification, a second backfilled row with status revoked (a disclosed fork: spec 2.3 says "a second revoked row";
--    change_kind stays backfilled because the row is reconstructed and has no recording person, ck_qualification_status_history_recorded_by),
--    effective_on = the site-local date of the latest qualification.revoked audit event of the qualification, else of updated_at, never
--    before the first row's effective_on. Its seq is after the first row's (inserted in a later statement).
-- Both rows carry a fixed reason (10 or more characters: every reconstructed row is back-dated, ck_qualification_status_history_reason).
-- Idempotent: statement 1 skips a qualification with any history row; statement 2 skips one with a revoked-status row or any row that is not
-- backfilled. FORCE row-level security applies to the migration owner, so SELECT (and for the new table INSERT) policies for ww_owner are
-- created for the duration of the statements and dropped after (the M046 ww_m046_seed precedent).
-- Locks: none beyond row inserts into the new table and reads (INSERT ... SELECT ... NOT EXISTS).

CREATE POLICY ww_m249_seed ON app.qualification AS PERMISSIVE FOR SELECT TO ww_owner USING (true);
CREATE POLICY ww_m249_seed ON app.app_user AS PERMISSIVE FOR SELECT TO ww_owner USING (true);
CREATE POLICY ww_m249_seed ON app.site AS PERMISSIVE FOR SELECT TO ww_owner USING (true);
CREATE POLICY ww_m249_seed ON audit.audit_event AS PERMISSIVE FOR SELECT TO ww_owner USING (entity_type = 'qualification' AND action = 'qualification.revoked');
CREATE POLICY ww_m249_seed ON app.qualification_status_history AS PERMISSIVE FOR ALL TO ww_owner USING (true) WITH CHECK (change_kind = 'backfilled');

-- ---------------------------------------------------------------- 1. the first row of every qualification
INSERT INTO app.qualification_status_history (org_id, id, qualification_id, user_id, qualification_type_id, change_kind, status,
  certificate_number, issuer, issued_on, expires_on, effective_on, reason, recorded_by, created_by, updated_by)
SELECT q.org_id, uuidv7(), q.id, q.user_id, q.qualification_type_id, 'backfilled', 'valid',
  q.certificate_number, q.issuer, q.issued_on, q.expires_on,
  coalesce(q.issued_on, (q.created_at AT TIME ZONE coalesce(s.time_zone, 'UTC'))::date),
  'Reconstructed by migration M249 from the stored qualification (not observed)', NULL,
  '01900000-0000-7000-8000-000000000001'::uuid, '01900000-0000-7000-8000-000000000001'::uuid
FROM app.qualification q
JOIN app.app_user u ON u.org_id = q.org_id AND u.id = q.user_id
LEFT JOIN app.site s ON s.org_id = u.org_id AND s.id = u.primary_site_id
WHERE NOT EXISTS (SELECT 1 FROM app.qualification_status_history h WHERE h.org_id = q.org_id AND h.qualification_id = q.id)
ORDER BY q.org_id, q.id;

-- ---------------------------------------------------------------- 2. the revocation of a stored revoked qualification
INSERT INTO app.qualification_status_history (org_id, id, qualification_id, user_id, qualification_type_id, change_kind, status,
  certificate_number, issuer, issued_on, expires_on, effective_on, reason, recorded_by, created_by, updated_by)
SELECT q.org_id, uuidv7(), q.id, q.user_id, q.qualification_type_id, 'backfilled', 'revoked',
  q.certificate_number, q.issuer, q.issued_on, q.expires_on,
  greatest(first_row.effective_on,
           (coalesce((SELECT max(e.occurred_at) FROM audit.audit_event e
                      WHERE e.org_id = q.org_id AND e.entity_type = 'qualification' AND e.entity_id = q.id AND e.action = 'qualification.revoked'),
                     q.updated_at) AT TIME ZONE coalesce(s.time_zone, 'UTC'))::date),
  'Reconstructed by migration M249 from the revocation audit event or the last update (not observed)', NULL,
  '01900000-0000-7000-8000-000000000001'::uuid, '01900000-0000-7000-8000-000000000001'::uuid
FROM app.qualification q
JOIN app.app_user u ON u.org_id = q.org_id AND u.id = q.user_id
LEFT JOIN app.site s ON s.org_id = u.org_id AND s.id = u.primary_site_id
JOIN LATERAL (SELECT min(h.effective_on) AS effective_on FROM app.qualification_status_history h
              WHERE h.org_id = q.org_id AND h.qualification_id = q.id) first_row ON first_row.effective_on IS NOT NULL
WHERE q.status = 'revoked'
  AND NOT EXISTS (SELECT 1 FROM app.qualification_status_history h
                  WHERE h.org_id = q.org_id AND h.qualification_id = q.id AND (h.status = 'revoked' OR h.change_kind <> 'backfilled'))
ORDER BY q.org_id, q.id;

DROP POLICY ww_m249_seed ON app.qualification_status_history;
DROP POLICY ww_m249_seed ON audit.audit_event;
DROP POLICY ww_m249_seed ON app.site;
DROP POLICY ww_m249_seed ON app.app_user;
DROP POLICY ww_m249_seed ON app.qualification;
