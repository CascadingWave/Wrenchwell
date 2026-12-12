-- M098 (Run 9 R3-FIX2 R3d-1, RS signatures and audit: review of 9c2127d..8e4c3c5). Additive only; no applied migration is edited (M001-M097 frozen).
-- 1. app.certification: one successor per certification. A correction names the certification it supersedes (supersedes_certification_id);
--    CertificationService serializes concurrent corrections of one predecessor (transaction-scoped advisory lock, K643) before its
--    "effective and not yet superseded" check, and this partial UNIQUE index is the database backstop: a second successor of the same
--    certification is refused with 23505 (answered 409). Rows that supersede nothing (NULL) are not constrained.
--    M095 ix_certification_supersedes_certification_id (the same columns, not unique) is kept: nothing is dropped in a fix migration, and the
--    planner prefers the unique index from here on; dropping the redundant one is a later cleanup (Tier 2).
-- Locks: CREATE UNIQUE INDEX takes a SHARE lock on app.certification while it builds (writes wait, reads continue); the table is small (a
-- certification is a person's signed act). R3-FIX G already refused a second correction, so the race is the only path to a duplicate.
-- Run 9 R4-FIX3 (ruling K659: edited in place, M098 is on the feature branch only, never merged or applied to a shared environment): an
-- install that ran R3 before the rule may hold two successors of one certification. The pre-check below stops the migration with a message
-- naming every predecessor and its duplicate successor ids; signed certifications are append-only and are never deduplicated here.

-- ---------------------------------------------------------------- 1. app.certification one successor (R3d-1)
DO $$
DECLARE
  duplicates text;
BEGIN
  SELECT string_agg(format('certification %s is superseded by %s', g.supersedes_certification_id, g.successors), '; ' ORDER BY g.supersedes_certification_id)
    INTO duplicates
  FROM (SELECT c.supersedes_certification_id, string_agg(c.id::text, ', ' ORDER BY c.certified_at, c.id) AS successors
        FROM app.certification c
        WHERE c.supersedes_certification_id IS NOT NULL
        GROUP BY c.org_id, c.supersedes_certification_id
        HAVING count(*) > 1) g;
  IF duplicates IS NOT NULL THEN
    RAISE EXCEPTION 'M098: one successor per certification is required, and duplicate successors exist: %', duplicates
      USING HINT = 'Signed certifications are append-only and are not deduplicated by the migration; resolve the duplicates by a recorded ruling, then run it again.';
  END IF;
END
$$;

CREATE UNIQUE INDEX ux_certification_supersedes ON app.certification (org_id, supersedes_certification_id) WHERE supersedes_certification_id IS NOT NULL;
