-- M207 (Run 8 wiring round W4a, ruling K8-96 (2)/(4); MR8-18-AC1, MOB-09-R8-AC2). Additive only: M201 is not edited.
-- "Keep mine" on the phone no longer resubmits the operation over the office value; it raises the conflict for the planner
-- WITH the technician's reason. app.sync_conflict.device_reason holds that reason (trimmed by the service, 1 to 500
-- characters, the same cap as the planner's resolution_reason); null when the technician gave none (and on every row
-- raised before M207). The reason is set once at raise and never changes afterwards (tg_immutable_device_reason, WW003).
-- Locks: ADD COLUMN without a default is a catalog-only change (no table rewrite); the CHECK is validated against a
-- column that is null on every existing row; one new trigger.
ALTER TABLE app.sync_conflict ADD COLUMN device_reason text
  CONSTRAINT ck_sync_conflict_device_reason CHECK (device_reason IS NULL OR char_length(btrim(device_reason)) BETWEEN 1 AND 500);
CREATE TRIGGER tg_immutable_device_reason BEFORE UPDATE ON app.sync_conflict
  FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable('device_reason');
