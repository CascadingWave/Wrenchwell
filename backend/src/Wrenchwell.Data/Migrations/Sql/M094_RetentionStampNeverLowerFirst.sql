-- M094 (Run 9 round R2, PEN-15-AC2; Addendum D20). Additive only: M001-M093 are not edited; no function is replaced.
-- The monotonic rule of rules.retention_stamp (rules.tg_retention_stamp_monotonic, M006, kept unchanged) is attached a second time under a
-- name that fires first (BEFORE UPDATE triggers fire in name order): a shortening of retain_until is refused with its own message
-- ("retain_until cannot be shortened", WW002) before the row version check of tg_bump_row_version answers a stale-version error. The
-- original trigger stays; the function runs twice on an allowed update (idempotent checks, no write).
-- Locks: CREATE TRIGGER takes a brief SHARE ROW EXCLUSIVE lock on rules.retention_stamp.
CREATE TRIGGER tg_a_retention_stamp_never_lower BEFORE UPDATE ON rules.retention_stamp
  FOR EACH ROW EXECUTE FUNCTION rules.tg_retention_stamp_monotonic();
