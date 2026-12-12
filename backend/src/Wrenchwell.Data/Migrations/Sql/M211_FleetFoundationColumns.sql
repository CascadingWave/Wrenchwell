-- M211 (Run 13 round R1, Pack B Fleet foundation; Functional Spec Fleet R1 sections 2.2 and 2.3; Addendum FL2, FL3, FL5, FL14, FL26; rulings
-- F1200, F1205, F1206). Additive only: M001-M130 and M200-M210 are not edited. No new table, no data change (existing rows keep null or the
-- default).
-- 1. app.asset_class.pack_config jsonb NULL (FL2, FL3, FL5): the class rules a pack ships (fleet_class, required_fields, protected_fields,
--    action_verbs, disposal_reason_list, disposal_guards, meters), validated at load and copied to the class row at switch-on and when a newer
--    content version is pinned (so not immutable). A JSON object when set (ck_asset_class_pack_config). The existing tg_immutable_keys of
--    M008 names no extra column, so the new column is updatable.
-- 2. app.hold.content_version_id uuid NULL (FL26, F1205): the pack content version the hold was placed under (FK platform.pack_content_version
--    (id), the single-column key of that platform table, as M110 packet_required_item; indexed where set). app.hold.clearance_rule_snapshot
--    jsonb NULL (FL26): the clearance rule copied at placement (a JSON object when set). Both are a placement stamp: null when the hold has no
--    pack source, and never changed after the insert (tg_immutable_placement_stamp, WW003). The frozen M099 triggers are unchanged: its
--    tg_immutable_keys argument list cannot gain the columns (M099 is frozen), so the new trigger carries them; tg_a_hold_frozen (a cleared
--    hold never changes) covers them already, as it compares the state only.
-- 3. app.meter.code text NULL (F1206): the stable code of a class meter (for example odometer, engine_hours), ^[a-z][a-z0-9_]{0,59}$; one
--    meter per asset and code (ux_meter_code, partial: rows with a code only). Write-once (tg_b_meter_code_write_once, the M095
--    app.tg_r3_write_once, WW001): a provisioner may stamp an existing meter once; a set code never changes. The M009 tg_immutable_keys names no
--    extra column.
-- 4. app.checklist_template.empty_allowed boolean NOT NULL DEFAULT false (FL14, FLT-10-AC2): a template the pack ships without steps; starting
--    an inspection or checklist from an empty template is refused by the service (422 template_empty). The M037 tg_immutable_keys names kind,
--    created_at and created_by only, so the column is updatable.
-- Locks: ADD COLUMN nullable, or with a constant default (catalog only, no rewrite); each CHECK is added NOT VALID and validated after (a scan
-- without rewrite under SHARE UPDATE EXCLUSIVE); the FK is added NOT VALID and validated after (no existing row holds a value); the indexes are
-- partial and small (rows with a value only); CREATE TRIGGER takes a short SHARE ROW EXCLUSIVE lock on app.hold and app.meter.

-- ---------------------------------------------------------------- 1. asset_class.pack_config
ALTER TABLE app.asset_class ADD COLUMN pack_config jsonb;
ALTER TABLE app.asset_class ADD CONSTRAINT ck_asset_class_pack_config CHECK (
  pack_config IS NULL OR jsonb_typeof(pack_config) = 'object') NOT VALID;
ALTER TABLE app.asset_class VALIDATE CONSTRAINT ck_asset_class_pack_config;

-- ---------------------------------------------------------------- 2. hold placement stamp
ALTER TABLE app.hold ADD COLUMN content_version_id uuid;
ALTER TABLE app.hold ADD COLUMN clearance_rule_snapshot jsonb;
ALTER TABLE app.hold ADD CONSTRAINT fk_hold_content_version_id FOREIGN KEY (content_version_id) REFERENCES platform.pack_content_version (id) NOT VALID;
ALTER TABLE app.hold VALIDATE CONSTRAINT fk_hold_content_version_id;
ALTER TABLE app.hold ADD CONSTRAINT ck_hold_clearance_rule_snapshot CHECK (
  clearance_rule_snapshot IS NULL OR jsonb_typeof(clearance_rule_snapshot) = 'object') NOT VALID;
ALTER TABLE app.hold VALIDATE CONSTRAINT ck_hold_clearance_rule_snapshot;
CREATE INDEX ix_hold_content_version_id ON app.hold (content_version_id) WHERE content_version_id IS NOT NULL;
CREATE TRIGGER tg_immutable_placement_stamp BEFORE UPDATE ON app.hold FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable('content_version_id', 'clearance_rule_snapshot');

-- ---------------------------------------------------------------- 3. meter.code
ALTER TABLE app.meter ADD COLUMN code text;
ALTER TABLE app.meter ADD CONSTRAINT ck_meter_code CHECK (code IS NULL OR code ~ '^[a-z][a-z0-9_]{0,59}$') NOT VALID;
ALTER TABLE app.meter VALIDATE CONSTRAINT ck_meter_code;
CREATE UNIQUE INDEX ux_meter_code ON app.meter (org_id, asset_id, code) WHERE code IS NOT NULL;
CREATE TRIGGER tg_b_meter_code_write_once BEFORE UPDATE ON app.meter FOR EACH ROW EXECUTE FUNCTION app.tg_r3_write_once('code');

-- ---------------------------------------------------------------- 4. checklist_template.empty_allowed
ALTER TABLE app.checklist_template ADD COLUMN empty_allowed boolean DEFAULT false NOT NULL;
