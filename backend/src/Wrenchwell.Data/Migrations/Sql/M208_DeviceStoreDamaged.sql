-- M208 (Run 8 wiring round W5a, ruling K8-101 (5); MR8-11-AC5). Additive only: M200 is not edited.
-- The device report (PUT /api/v1/mobile/devices/{id}) carries storeDamaged: true when the app found its local store damaged
-- and rebuilt it; each such report adds one to app.mobile_device.store_damaged_count and sets last_store_damaged_at (UTC, server
-- time). The admin device list shows the count. A report without the flag changes neither column. Every existing row starts at 0
-- with no time.
-- Locks: ADD COLUMN with a constant default is a catalog-only change on PostgreSQL 11 and later (no table rewrite); the CHECK is
-- validated against the default 0 on every existing row.
ALTER TABLE app.mobile_device ADD COLUMN store_damaged_count integer DEFAULT 0 NOT NULL
  CONSTRAINT ck_mobile_device_store_damaged_count CHECK (store_damaged_count >= 0);
ALTER TABLE app.mobile_device ADD COLUMN last_store_damaged_at timestamptz;
