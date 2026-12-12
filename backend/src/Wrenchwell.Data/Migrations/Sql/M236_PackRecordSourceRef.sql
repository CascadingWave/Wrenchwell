-- M236 (Run 14 round R4, the write-once source reference of a pack record; Functional Spec Refrigerant R4 sections 2.2, 2.4 (M250), 3.1 and
-- 4.1; REF-38; Addendum RR11, RC16). The spec's proposed number M250 is taken as M236 (RC16: the next free number after M234; M235 is left
-- to the parallel review-fix migration). Additive only: M001-M130 and M200-M235 are not edited. No new table, no data change (every
-- existing row gets null, which every new CHECK and the partial index hold).
-- app.pack_record (M089) gains:
-- 1. source_ref text NULL: the idempotency key of a record created once from a source fact, for the refrigerant exceedance
--    exceedance:<appliance asset id>:<root run id> (R3 H3); R5 and R7 use it too, so the CHECK is generic: 1 to 200 characters, no
--    whitespace (ck_pack_record_source_ref). Null for every record that is not keyed by a source.
-- 2. ux_pack_record_source_ref (org_id, record_type_id, source_ref) WHERE source_ref IS NOT NULL: one record per key and record type IN AN
--    ORGANIZATION (a second organization's equal key creates its own record, spec 10 NC). GetOrCreateAsync catches 23505 on this name and
--    returns the winner (REF-38: replayed five times gives one record).
-- 3. tg_immutable_source_ref (BEFORE UPDATE, platform.tg_immutable, WW003): the key is written at insert and never changes afterwards
--    (null to a value is refused too: a record is keyed when it is created). A SEPARATE trigger (the M215 / M222 precedent), so the M089
--    tg_immutable_keys list is not recreated.
-- The closed regulated seal (M089 tg_a_pack_record_guard) and the lock guard (M114) are unchanged.
-- Locks: ADD COLUMN nullable without default (catalog only, no rewrite); the CHECK is added NOT VALID and validated after (a scan without
-- rewrite under SHARE UPDATE EXCLUSIVE); CREATE UNIQUE INDEX builds over app.pack_record under SHARE (writes to pack records wait for the
-- build; every existing row is outside the predicate, so the index is empty and the scan is the only cost). Flagged for Gate 3 as a scan
-- of a growing table; CREATE TRIGGER takes a short SHARE ROW EXCLUSIVE lock.

ALTER TABLE app.pack_record ADD COLUMN source_ref text;
ALTER TABLE app.pack_record ADD CONSTRAINT ck_pack_record_source_ref CHECK (source_ref IS NULL OR source_ref ~ '^\S{1,200}$') NOT VALID;
ALTER TABLE app.pack_record VALIDATE CONSTRAINT ck_pack_record_source_ref;
-- one record per source key and record type in an organization (REF-38)
CREATE UNIQUE INDEX ux_pack_record_source_ref ON app.pack_record (org_id, record_type_id, source_ref) WHERE source_ref IS NOT NULL;
-- written once, at insert (WW003)
CREATE TRIGGER tg_immutable_source_ref BEFORE UPDATE ON app.pack_record FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable('source_ref');
