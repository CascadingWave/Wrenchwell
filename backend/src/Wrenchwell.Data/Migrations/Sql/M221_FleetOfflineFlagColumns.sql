-- M221 (Run 13 round R5, Pack B Fleet guardrails and carried fixes; Functional Spec Fleet R5 section 2; entry FLT-60 Design; ruling FL24; build
-- contract r5_contract.md item 9). Additive only: M001-M130 and M200-M220 are not edited. No new table, no data change, RLS and org_id unchanged
-- (the existing app.pack_record and its policies).
-- 1. app.pack_record.offline_unverified boolean NOT NULL DEFAULT false (FLT-60-AC1, AC6): the server's own verdict that a report captured offline
--    was made against a stale hold cache (capturedAt - holdCheckAsOf over the staleness limit) or that a hold of the vehicle started between the
--    device's hold check and the server's receipt. A regulated report is stored, never dropped, and the flag shows the doubt; a client claim is
--    ignored. Every existing row reads false (the default).
-- 2. app.pack_record.client_hold_as_of timestamptz NULL (FLT-60 Design): the as-of instant of the cached hold status the device used (the
--    request's holdCheckAsOf, UTC). Null: a web entry or a report made before R5.
-- Locks: ADD COLUMN with a constant default and a nullable ADD COLUMN are catalog-only changes (no table rewrite on PostgreSQL 11 and later).

-- ---------------------------------------------------------------- 1. offline verdict
ALTER TABLE app.pack_record ADD COLUMN offline_unverified boolean NOT NULL DEFAULT false;

-- ---------------------------------------------------------------- 2. device hold check instant
ALTER TABLE app.pack_record ADD COLUMN client_hold_as_of timestamptz;
