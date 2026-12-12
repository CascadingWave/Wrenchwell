-- M259 (Run 13b round R2, the area of a timed entry; HCF-23). Additive only: M001-M130 and M200-M258 are not edited. No new table, no
-- data change: every existing entry gets a null area.
-- app.record_timed_entry gains area text NULL (the area the entry was taken in), 1 to 120 characters when set (ck_record_timed_entry_area).
-- The table stays append-only (M100: tg_reject_update, tg_reject_delete, tg_reject_truncate): the area is written at insert only, so no
-- trigger changes. tg_record_timed_entry_guard (M100, BEFORE INSERT) reads only org_id, plan_id and is_addendum of NEW, so the new column
-- does not change what it accepts or refuses.
-- Re-runnable: ADD COLUMN IF NOT EXISTS, and the CHECK is dropped IF EXISTS before it is added.
-- Locks: ADD COLUMN nullable is catalog only (no rewrite); the CHECK is added NOT VALID (a short ACCESS EXCLUSIVE lock, no scan) and
-- validated after (a scan without rewrite under SHARE UPDATE EXCLUSIVE).

ALTER TABLE app.record_timed_entry ADD COLUMN IF NOT EXISTS area text;
ALTER TABLE app.record_timed_entry DROP CONSTRAINT IF EXISTS ck_record_timed_entry_area;
ALTER TABLE app.record_timed_entry ADD CONSTRAINT ck_record_timed_entry_area CHECK (area IS NULL OR char_length(area) BETWEEN 1 AND 120) NOT VALID;
ALTER TABLE app.record_timed_entry VALIDATE CONSTRAINT ck_record_timed_entry_area;
