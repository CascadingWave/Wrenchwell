-- M215 (Run 13 round R2, Pack B Fleet DVIR; Functional Spec Fleet R2 section 2 rows 26 and 33; Addendum FL9; rulings F1212, F1219).
-- Additive only: M001-M130 and M200-M214 are not edited. No new table, no data change.
-- app.pack_record (M089) gains the occurrence of a record whose layout declares an occurrence block (the DVIR layout v1: occurred_at,
-- late_margin_minutes 60, future_tolerance_minutes 2, reason_field late_reason), exactly as the M209 pre-use check and every other
-- occurredAt of a work record:
-- 1. occurred_at timestamptz NULL: the time the report was done (null for a record of a layout without an occurrence block and for every
--    existing row).
-- 2. late_entry boolean NOT NULL DEFAULT false: the record was entered later than the late margin after occurred_at.
-- 3. late_reason text NULL: the reason given for a late entry, 1 to 500 characters trimmed (ck_pack_record_late_reason).
--    ck_pack_record_late: a late entry carries its reason and its occurred_at.
-- All three are written at insert and never change (tg_immutable_occurrence, WW003): the occurrence is part of the report as made, so a
-- draft record, a locked record (M114 tg_b_pack_record_lock, unchanged: it guards fields, title, asset_id and the lock columns) and a
-- closed regulated record (M089 tg_a_pack_record_guard, unchanged: it freezes every column but row_version and updated_*) all refuse a
-- change of them. A correction is an addendum. The future tolerance and the margin are rules the service applies (pack layout data).
-- 4. ix_pack_record_created_by_occurred_at (org_id, created_by, occurred_at): a person's reports by time (row 33: the driver's recent
--    reports, the late-after-use check).
-- Locks: ADD COLUMN nullable, or with a constant default (catalog only, no rewrite); each CHECK is added NOT VALID and validated after (a
-- scan without rewrite under SHARE UPDATE EXCLUSIVE); CREATE INDEX builds over app.pack_record under SHARE (writes to pack records wait for
-- the build; a pack record table of a demo or dev database is small); CREATE TRIGGER takes a short SHARE ROW EXCLUSIVE lock.

ALTER TABLE app.pack_record ADD COLUMN occurred_at timestamptz;
ALTER TABLE app.pack_record ADD COLUMN late_entry boolean DEFAULT false NOT NULL;
ALTER TABLE app.pack_record ADD COLUMN late_reason text;
ALTER TABLE app.pack_record ADD CONSTRAINT ck_pack_record_late_reason CHECK (
  late_reason IS NULL OR char_length(btrim(late_reason)) BETWEEN 1 AND 500) NOT VALID;
ALTER TABLE app.pack_record VALIDATE CONSTRAINT ck_pack_record_late_reason;
ALTER TABLE app.pack_record ADD CONSTRAINT ck_pack_record_late CHECK (
  NOT late_entry OR (late_reason IS NOT NULL AND occurred_at IS NOT NULL)) NOT VALID;
ALTER TABLE app.pack_record VALIDATE CONSTRAINT ck_pack_record_late;
CREATE INDEX ix_pack_record_created_by_occurred_at ON app.pack_record (org_id, created_by, occurred_at);
CREATE TRIGGER tg_immutable_occurrence BEFORE UPDATE ON app.pack_record FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable('occurred_at', 'late_entry', 'late_reason');
