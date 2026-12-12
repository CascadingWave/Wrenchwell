-- M222 (Run 13 Gate 4 Compliance/Security fix loop, finding CS13-19; Low, latent). Additive only: M001-M130 and M200-M221 are not edited. No new
-- table, no new column, no data change, RLS and org_id unchanged (the existing app.pack_record and its policies).
-- The M221 offline verdict is the server's own judgment, written once at create (FleetDriverService, FLT-60): app.pack_record.offline_unverified
-- and client_hold_as_of never change afterwards (WW003), as the occurrence columns of M215 (tg_immutable_occurrence) never change. The
-- application role keeps its UPDATE grant on the other columns of app.pack_record (M089).
-- Locks: CREATE TRIGGER takes a SHARE ROW EXCLUSIVE lock on app.pack_record for the catalog change only (no scan, no rewrite).

CREATE TRIGGER tg_immutable_offline_verdict BEFORE UPDATE ON app.pack_record FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable('offline_unverified', 'client_hold_as_of');
