-- M241 (Run 14 round R4, pack work order types and templates; Functional Spec Refrigerant R4 sections 2.1 (work_order_types,
-- work_order_templates), 2.4 (M256) and 4.9; REF-41; Addendum RR15, RC16). The spec's proposed number M256 is taken as M241 (RC16).
-- Additive only: M001-M130 and M200-M240 are not edited. No new table, no data change (every existing row gets null, which every CHECK and
-- partial index holds).
-- app.work_order_type_setting (M030) and app.work_order_template (M037) gain the pack identity their provisioners stamp at switch-on and
-- content adopt (WorkOrderTypesPackHandler, WorkOrderTemplatesPackHandler):
-- 1. pack_code text NULL (the platform pack code shape, as rules.record_type.pack_code M089) and pack_item_code text NULL (1 to 120
--    characters, the M127 item code bound): both or neither (ck_..._pack_item). Null for a licensee row.
-- 2. Unique per organization (the provisioner's idempotency, RR15): ux_work_order_type_setting_pack_item (org_id, pack_code,
--    pack_item_code) WHERE pack_item_code IS NOT NULL, and ux_work_order_template_pack_item (org_id, pack_code, pack_item_code) WHERE
--    pack_item_code IS NOT NULL AND status = 'active'. Disclosed forks: the key includes pack_code (two packs may name an item alike, the
--    M127 note), where the spec writes (org_id, pack_item_code); and the template key is among ACTIVE rows only, because spec 4.9 makes a
--    changed definition a new template (the old one retired, the new one active, same code), work_order_template having no version column.
-- 3. tg_immutable_pack_item (BEFORE UPDATE, platform.tg_immutable, WW003) on both tables: the pack identity is written at insert and never
--    changes (the provisioner never overwrites or adopts an existing licensee row: spec 4.9 "never overwrite an existing code"). Unlike
--    M127, which lets a provisioner stamp an existing class, these rows are created by the provisioner.
-- Locks: ADD COLUMN nullable (catalog only, no rewrite); each CHECK is added NOT VALID and validated after (a scan without rewrite); the
-- partial unique indexes are empty at build (small configuration tables); CREATE TRIGGER takes a short SHARE ROW EXCLUSIVE lock.

-- ---------------------------------------------------------------- 1. work_order_type_setting
ALTER TABLE app.work_order_type_setting ADD COLUMN pack_code text;
ALTER TABLE app.work_order_type_setting ADD COLUMN pack_item_code text;
ALTER TABLE app.work_order_type_setting ADD CONSTRAINT ck_work_order_type_setting_pack_item CHECK (
  (pack_code IS NULL) = (pack_item_code IS NULL)
  AND (pack_code IS NULL OR pack_code ~ '^[a-z][a-z0-9_]{1,59}$')
  AND (pack_item_code IS NULL OR char_length(pack_item_code) BETWEEN 1 AND 120)) NOT VALID;
ALTER TABLE app.work_order_type_setting VALIDATE CONSTRAINT ck_work_order_type_setting_pack_item;
CREATE UNIQUE INDEX ux_work_order_type_setting_pack_item ON app.work_order_type_setting (org_id, pack_code, pack_item_code) WHERE pack_item_code IS NOT NULL;
CREATE TRIGGER tg_immutable_pack_item BEFORE UPDATE ON app.work_order_type_setting FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable('pack_code', 'pack_item_code');

-- ---------------------------------------------------------------- 2. work_order_template
ALTER TABLE app.work_order_template ADD COLUMN pack_code text;
ALTER TABLE app.work_order_template ADD COLUMN pack_item_code text;
ALTER TABLE app.work_order_template ADD CONSTRAINT ck_work_order_template_pack_item CHECK (
  (pack_code IS NULL) = (pack_item_code IS NULL)
  AND (pack_code IS NULL OR pack_code ~ '^[a-z][a-z0-9_]{1,59}$')
  AND (pack_item_code IS NULL OR char_length(pack_item_code) BETWEEN 1 AND 120)) NOT VALID;
ALTER TABLE app.work_order_template VALIDATE CONSTRAINT ck_work_order_template_pack_item;
CREATE UNIQUE INDEX ux_work_order_template_pack_item ON app.work_order_template (org_id, pack_code, pack_item_code) WHERE pack_item_code IS NOT NULL AND status = 'active';
CREATE TRIGGER tg_immutable_pack_item BEFORE UPDATE ON app.work_order_template FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable('pack_code', 'pack_item_code');
