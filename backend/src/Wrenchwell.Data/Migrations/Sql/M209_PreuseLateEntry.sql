-- M209 (Run 8 wiring round W5b, ruling K8-102 "SERVER WORK for W5b"; the device pre-use submit). Additive only: M051 is not edited.
-- A pre-use check submitted from a device carries the time it was done (occurred_at, null = done at submitted_at) and, when that
-- time is earlier than the late-entry margin (rule workorders.timestamps / workorders.late_margin_minutes), the late flag and the
-- reason given, exactly as every other occurredAt of a work record. All three are written at insert; the row stays frozen
-- (tg_a_inspection_preuse_check_frozen, WW001). Every existing row is on time (late_entry false, no reason, no occurred_at).
-- Locks: ADD COLUMN with a constant default or no default is catalog-only (no table rewrite); the CHECKs are validated against
-- the defaults on every existing row.
ALTER TABLE app.inspection_preuse_check ADD COLUMN occurred_at timestamptz;
ALTER TABLE app.inspection_preuse_check ADD COLUMN late_entry boolean DEFAULT false NOT NULL;
ALTER TABLE app.inspection_preuse_check ADD COLUMN late_reason text
  CONSTRAINT ck_inspection_preuse_check_late_reason CHECK (late_reason IS NULL OR char_length(btrim(late_reason)) BETWEEN 1 AND 500);
ALTER TABLE app.inspection_preuse_check ADD CONSTRAINT ck_inspection_preuse_check_late CHECK (NOT late_entry OR late_reason IS NOT NULL);
