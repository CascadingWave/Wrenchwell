-- M127 (Run 12 review fix cluster E; fixitems_r4 items 4 and 6). Additive only: M001-M126 and M200-M210 are not edited. No new table,
-- no data change (rows materialized before M127 keep a null code; the services fall back to the name match for them, see below).
-- 1. app.asset_class.pack_item_code text NULL: the code of the asset_classes item of a switched-on pack this organization class was
--    materialized from (PackAssetClassProvisioner stamps it at switch-on). The return-to-service gate and the other pack readers follow the
--    item by this code, not by the class name, so a renamed pack class keeps its gate and a licensee class later given the pack class's
--    name gets none. A class without a code (a licensee class, or one materialized before M127) is matched by name only while no class of the
--    organization carries that item's code.
-- 2. app.checklist_template.pack_item_code text NULL: the code of the checklist_templates item a template was materialized from
--    (PackChecklistTemplateProvisioner stamps it, also on a half-created template it completes); the step recorder reads the pack step flag
--    skippable through it.
-- Each code: 1 to 120 characters (the pack validator's item code bound). Not unique (two packs may name an item alike) and not immutable (the provisioner stamps a class or template that existed before the code did). A partial index per
-- table serves the lookup by code.
-- Locks: ADD COLUMN nullable without default (catalog only, no rewrite); each CHECK is added NOT VALID and validated after (a scan without
-- rewrite under SHARE UPDATE EXCLUSIVE); each index is small (only rows with a code).

-- ---------------------------------------------------------------- 1. asset_class.pack_item_code
ALTER TABLE app.asset_class ADD COLUMN pack_item_code text;
ALTER TABLE app.asset_class ADD CONSTRAINT ck_asset_class_pack_item_code CHECK (
  pack_item_code IS NULL OR (char_length(pack_item_code) BETWEEN 1 AND 120)) NOT VALID;
ALTER TABLE app.asset_class VALIDATE CONSTRAINT ck_asset_class_pack_item_code;
CREATE INDEX ix_asset_class_pack_item_code ON app.asset_class (org_id, pack_item_code) WHERE pack_item_code IS NOT NULL;

-- ---------------------------------------------------------------- 2. checklist_template.pack_item_code
ALTER TABLE app.checklist_template ADD COLUMN pack_item_code text;
ALTER TABLE app.checklist_template ADD CONSTRAINT ck_checklist_template_pack_item_code CHECK (
  pack_item_code IS NULL OR (char_length(pack_item_code) BETWEEN 1 AND 120)) NOT VALID;
ALTER TABLE app.checklist_template VALIDATE CONSTRAINT ck_checklist_template_pack_item_code;
CREATE INDEX ix_checklist_template_pack_item_code ON app.checklist_template (org_id, pack_item_code) WHERE pack_item_code IS NOT NULL;
