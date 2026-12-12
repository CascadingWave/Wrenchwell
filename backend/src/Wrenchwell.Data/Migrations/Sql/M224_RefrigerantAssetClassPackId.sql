-- M224 (Run 14 round R1, Pack C HVAC and refrigerant foundation; Functional Spec Refrigerant R1 sections 2.1 and 13; Addendum RR1, RC1,
-- RC16; rulings F1300, F1351, F1355). Additive only: M001-M130 and M200-M223 are not edited. No new table, no data change (existing rows keep
-- null).
-- app.asset_class.pack_id uuid NULL (F8 of the R1 spec): the platform.pack that provisioned the class (for example refrigerant_appliance of
-- hvac_refrigerant). Set by PackAssetClassProvisioner when it creates the class and back-filled idempotently for a class found by its
-- pack_item_code; a pack-owned service passes it to IPackActivityGuard.EnsureActiveAsync(packId, siteId), so no pack-id literal exists in
-- Wrenchwell.Modules.*. Null for a licensee class. FK to the single-column key of the platform table (the M110 clock_template.pack_id
-- pattern), indexed where set. Not write-once here (the spec asks for none; existing Fleet classes get the value on the next switch-on or
-- adopt). The M008 tg_immutable_keys of app.asset_class names no extra column and is not recreated.
-- Locks: ADD COLUMN nullable without a default (catalog only, no rewrite); the FK is added NOT VALID and validated after (no existing row
-- holds a value: a short scan under SHARE UPDATE EXCLUSIVE); the index is partial (rows with a value only) on a small table.

-- ---------------------------------------------------------------- 1. asset_class.pack_id
ALTER TABLE app.asset_class ADD COLUMN pack_id uuid;
ALTER TABLE app.asset_class ADD CONSTRAINT fk_asset_class_pack_id FOREIGN KEY (pack_id) REFERENCES platform.pack (id) NOT VALID;
ALTER TABLE app.asset_class VALIDATE CONSTRAINT fk_asset_class_pack_id;
CREATE INDEX ix_asset_class_pack_id ON app.asset_class (pack_id) WHERE pack_id IS NOT NULL;
