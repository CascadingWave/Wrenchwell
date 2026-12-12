-- M128 (Run 12 review fix cluster H; fixitems_r4b cluster-F delta item 3; ruling F888). Additive only: M001-M127 and M200-M210 are not
-- edited. No new table, no data change (no backfill: steps materialized before M128 keep a null code and the step recorder falls back to the
-- label match for them only; no deployed database holds pack rows yet).
-- 1. app.checklist_template_step.pack_step_code text NULL: the stable code of the pack step (checklist_templates item steps[].code, shipped
--    content, structure only) a template step was materialized from. PackChecklistTemplateProvisioner stamps it on the steps it saves; a new
--    draft copies it with the step (ChecklistTemplateService.CopyStep), so a renamed pack step keeps it and a licensee step that reuses a pack
--    step's label has none.
-- 2. app.work_order_step.pack_step_code text NULL: the same code copied into the order's snapshot at materialization; the skippable flag of
--    the pack step is read through it. Part of the snapshot, so it joins the immutable column list (tg_immutable_keys re-created with the full
--    M100 list plus pack_step_code).
-- Each code: 1 to 120 characters (the pack validator's step code bound). Not unique (a code is unique within one pack template only) and
-- not indexed (read by the step's own row, never looked up by code).
-- Locks: ADD COLUMN nullable without default (catalog only, no rewrite); each CHECK is added NOT VALID and validated after (a scan without
-- rewrite under SHARE UPDATE EXCLUSIVE); the trigger swap takes a short ACCESS EXCLUSIVE lock on app.work_order_step.

-- ---------------------------------------------------------------- 1. checklist_template_step.pack_step_code
ALTER TABLE app.checklist_template_step ADD COLUMN pack_step_code text;
ALTER TABLE app.checklist_template_step ADD CONSTRAINT ck_checklist_template_step_pack_step_code CHECK (
  pack_step_code IS NULL OR (char_length(pack_step_code) BETWEEN 1 AND 120)) NOT VALID;
ALTER TABLE app.checklist_template_step VALIDATE CONSTRAINT ck_checklist_template_step_pack_step_code;

-- ---------------------------------------------------------------- 2. work_order_step.pack_step_code (snapshot, immutable)
ALTER TABLE app.work_order_step ADD COLUMN pack_step_code text;
ALTER TABLE app.work_order_step ADD CONSTRAINT ck_work_order_step_pack_step_code CHECK (
  pack_step_code IS NULL OR (char_length(pack_step_code) BETWEEN 1 AND 120)) NOT VALID;
ALTER TABLE app.work_order_step VALIDATE CONSTRAINT ck_work_order_step_pack_step_code;
DROP TRIGGER tg_immutable_keys ON app.work_order_step;
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_order_step FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'work_order_id', 'work_order_asset_id', 'sequence', 'source_template_id', 'source_version_id', 'source_step_id', 'step_type', 'label',
  'help_text', 'required', 'before_start', 'block_mode', 'unit_id', 'min_value', 'max_value', 'meter_id', 'max_length', 'min_count',
  'allow_before_after', 'meaning_id', 'signer_role_id', 'choices', 'on_fail', 'notify_role_ids', 'notify_user_ids', 'follow_up_type_id',
  'offer_out_of_service', 'created_at', 'created_by', 'limit_key', 'on_out_of_range', 'pack_step_code');
