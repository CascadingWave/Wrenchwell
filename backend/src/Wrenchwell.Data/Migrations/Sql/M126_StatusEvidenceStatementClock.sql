-- M126 (Run 12 round R4 fix; SAF-58-AC5, efficiency checklist A2). Relaxing only: M001-M125 and M200-M210 are not edited. No new table,
-- no new column, no data change.
-- The recorded time of an out-of-service or return-to-service status event and of a pre-use check is the database clock of the INSERT
-- statement (clock_timestamp()), not the start of the request's transaction (now()). Both writes run under the asset row lock (FOR NO KEY
-- UPDATE, F784), so the lock order is the order in which the evidence is stored; with now() a pass whose request transaction opened before
-- a return to service, then waited on the lock and was stored after the return committed, carried an earlier recorded time than the
-- clearing it waited for (a 1.1 ms inversion: the record read as a pass stored while the episode was still open). The statement clock makes
-- the recorded times follow the serialization order. Existing rows keep their values; the application never sends created_at.
-- 1. app.asset_status_event.created_at DEFAULT clock_timestamp() (was now(), M008).
-- 2. app.inspection_preuse_check.created_at DEFAULT clock_timestamp() (was now(), M051).
-- Locks: ALTER COLUMN SET DEFAULT is catalog only (a short ACCESS EXCLUSIVE lock, no rewrite).

ALTER TABLE app.asset_status_event ALTER COLUMN created_at SET DEFAULT clock_timestamp();
ALTER TABLE app.inspection_preuse_check ALTER COLUMN created_at SET DEFAULT clock_timestamp();
