-- M210 (Run 8 K8-136 F2, CSE final review cse_final_f86b3f3.md; OfflineSync spec v1 section 9, D13). Additive only: M201
-- and M205 are not edited. An administrator's ACCEPT of a held envelope replays it through its owning service only for
-- the replayable fact kinds; a signature, closeout, transition or stock issue is never replayed and is re-entered at the
-- office. The outcome was kept only in the audit row (quarantine.accepted "replayed") and the decision reason text, so the
-- device route could not tell the phone whether anything was applied. app.sync_quarantine_item.replayed holds it: set by
-- the accept in the same transaction (true = replayed, false = reviewed only); NULL while held or rejected.
-- No backfill: the table is under FORCE ROW LEVEL SECURITY, so a migration UPDATE does not reach tenant rows. A row
-- accepted before M210 stays NULL, which the device reads as NOT replayed (fail safe: never shown as sent); its audit row
-- keeps the true outcome.
-- Locks: ADD COLUMN with no default is catalog-only (no table rewrite); one CHECK, valid on every existing row.
ALTER TABLE app.sync_quarantine_item ADD COLUMN replayed boolean;
ALTER TABLE app.sync_quarantine_item ADD CONSTRAINT ck_sync_quarantine_item_replayed CHECK (replayed IS NULL OR status = 'accepted');
