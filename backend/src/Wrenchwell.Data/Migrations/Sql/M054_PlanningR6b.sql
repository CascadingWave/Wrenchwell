-- M054 (Run 4 round R6b, planning: PLN-05, PLN-06, PLN-07, PLN-11, PLN-15; Functional Spec Planning v1 sections 5, 7.6 and
-- 7.8; Developer forks K119 (this migration), K121 (readiness) and K126 (crafts)). Additive only; M001-M053 are not edited.
-- Nothing is deleted. No new table.
-- 1. app.work_order, the readiness override (K119, K121; spec 7.8 "force ready"): readiness_forced_at,
--    readiness_forced_by (a user of the organization, fk_work_order_readiness_forced_by) and readiness_forced_reason
--    (1 to 500 characters, not blank), all null or all set (ck_work_order_readiness_forced). Columns on the order rather
--    than a separate table (the M043 broke-in override precedent): the readiness itself is computed, never stored, and the
--    override is one current fact of the order. No Run 3 work_order trigger is touched: tg_work_order_closed_freeze
--    compares the whole row, so once the order is Closed the three columns are sealed with the rest of it (they are not
--    reopen columns); tg_immutable_keys does not list them (they change while the order is open). A second force
--    overwrites the three columns; clearing them on a reschedule (K119) and refusing a force over a not_ok permit (K121)
--    are the service's rules (the permit state is computed for the scheduled date, which SQL cannot see). The history is
--    the move or order event payload (spec 10 gap G-2; no new audit event name). Writing the columns bumps
--    work_order.row_version (tg_bump_row_version) like any order change.
-- 2. app.qualification, the primary craft (K119, K126; ruling R-P4: crafts are the person's qualifications, no craft
--    table): is_primary boolean DEFAULT false NOT NULL; at most one primary qualification per person
--    (ux_qualification_primary, partial unique index (org_id, user_id) WHERE is_primary; 23505 on a second one). No
--    primary flag or equivalent existed on app.qualification (M004) or in any later migration. Moving the primary from
--    one qualification to another clears the old flag before setting the new one (the index is not deferrable). The flag
--    is independent of status: a primary qualification that expires or is revoked keeps the flag (the service decides
--    what an expired primary means for capacity by craft). app.qualification keeps its M004 grants and triggers.
-- 3. app.person_preference.pref_key (fork K128 (1); spec 2.11, 7.3, 7.9): the M025 CHECK is widened with the two planning keys
--    scheduling.backlog.views (the backlog's saved views, K120) and scheduling.myday.order (My day's remembered order, K122). Dropped and
--    re-added under its own name with every earlier value (the M029 widening pattern); no row changes (every existing key is still allowed).
-- Rule sets (new versions only: scheduling.board v2, scheduling.capacity v2; new sets scheduling.backlog, scheduling.myday,
-- scheduling.export, scheduling.digest, scheduling.readiness v1) and the notification type schedule_not_ready are seeded by
-- SystemSeeder (system-seed.json), not here.
-- Locks: work_order gets three nullable columns (catalog only, no rewrite), one CHECK and one key added NOT VALID and then
-- validated (SHARE UPDATE EXCLUSIVE during the scan; every existing row has the columns null) and one partial index (built
-- inside the migration transaction: SHARE lock on app.work_order for the build, reads continue, writes wait; the index is
-- partial on a column that is null on every existing row). qualification gets a NOT NULL column with a constant default
-- (catalog only since PostgreSQL 11, no rewrite) and a partial unique index over no rows (every existing row is false).
-- person_preference: the CHECK is dropped and re-added (ACCESS EXCLUSIVE for the validating scan of the small per-person table).

-- ---------------------------------------------------------------- 1. work_order readiness override (K119)
ALTER TABLE app.work_order ADD COLUMN readiness_forced_at timestamptz;
ALTER TABLE app.work_order ADD COLUMN readiness_forced_by uuid;
ALTER TABLE app.work_order ADD COLUMN readiness_forced_reason text CHECK (readiness_forced_reason IS NULL OR char_length(btrim(readiness_forced_reason)) BETWEEN 1 AND 500);
ALTER TABLE app.work_order ADD CONSTRAINT ck_work_order_readiness_forced CHECK (
  (readiness_forced_by IS NULL) = (readiness_forced_at IS NULL)
  AND (readiness_forced_by IS NULL) = (readiness_forced_reason IS NULL)) NOT VALID;
ALTER TABLE app.work_order VALIDATE CONSTRAINT ck_work_order_readiness_forced;
ALTER TABLE app.work_order ADD CONSTRAINT fk_work_order_readiness_forced_by FOREIGN KEY (org_id, readiness_forced_by) REFERENCES app.app_user (org_id, id) NOT VALID;
ALTER TABLE app.work_order VALIDATE CONSTRAINT fk_work_order_readiness_forced_by;
CREATE INDEX ix_work_order_readiness_forced_by ON app.work_order (org_id, readiness_forced_by) WHERE readiness_forced_by IS NOT NULL;

-- ---------------------------------------------------------------- 2. qualification primary craft (K119, K126)
ALTER TABLE app.qualification ADD COLUMN is_primary boolean DEFAULT false NOT NULL;
CREATE UNIQUE INDEX ux_qualification_primary ON app.qualification (org_id, user_id) WHERE is_primary;

-- ---------------------------------------------------------------- 3. person_preference planning keys (K128)
ALTER TABLE app.person_preference DROP CONSTRAINT person_preference_pref_key_check;
ALTER TABLE app.person_preference ADD CONSTRAINT person_preference_pref_key_check CHECK (pref_key IN ('menu.groups','menu.narrow','menu.favorites','recents','view.density','view.text_size','view.theme','scheduling.backlog.views','scheduling.myday.order') OR pref_key ~ '^filters\.[a-z0-9-]{1,40}$');
