-- M205 (Run 8 round R4b review fix, ruling K8-66 S4; OfflineSync spec v1 section 9, D13). Additive only: M201 and M203
-- are not edited. A quarantine envelope now carries the operation's author user id; the intake records that author only
-- when that user has held a session on that device, otherwise it records the device owner and marks the author
-- UNVERIFIED. app.sync_quarantine_item.author_verified holds that fact. Existing rows were all recorded as the device
-- owner by the device's own credential, so they are verified (DEFAULT true backfills them correctly).
-- The flag is set once at intake and never changes afterwards (tg_immutable_author_verified, WW003): an attribution an
-- administrator decides on cannot be upgraded to verified later.
-- Locks: ADD COLUMN with a constant non-volatile default is a catalog-only change in PostgreSQL 11+ (no table rewrite);
-- one new trigger.
ALTER TABLE app.sync_quarantine_item ADD COLUMN author_verified boolean DEFAULT true NOT NULL;
CREATE TRIGGER tg_immutable_author_verified BEFORE UPDATE ON app.sync_quarantine_item
  FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable('author_verified');
