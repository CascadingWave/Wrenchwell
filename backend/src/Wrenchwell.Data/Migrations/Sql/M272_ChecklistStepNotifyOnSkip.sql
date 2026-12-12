-- M272 (Run 15 round R5, the skip notice of a checklist step; Functional Spec Pack D R5 sections 3.3, 3.8 and 10 (proposed M300);
-- FDA-07, FDA-11, RC1, RC3; Addendum PD31, fork F1600: the next free number; F1625: the notice type is the step's own pack data, no pack
-- literal in core). Additive only: M001-M130 and M200-M271 are not edited. No new table, no data change: every existing step gets
-- notify_on_skip false (the built behaviour: a skipped step notifies nobody, spec P12).
-- 1. app.checklist_template_step.notify_on_skip boolean NOT NULL DEFAULT false: a skip of this step notifies the step's notify roles
--    (notify_role_ids, M037) once. Written by the pack checklist provisioner from the step content key notify_on_skip, or by the licensee
--    on a draft. Triggers stay as M037 left them: tg_checklist_version_child_frozen (WW001) refuses any insert or update of a step whose
--    version is not a draft, whole row, so the new column is frozen with a published version; tg_immutable_keys of the template step
--    lists version_id, created_at and created_by only, so the new column is not added to it (the M261 note_required_on_range precedent).
-- 2. app.work_order_step.notify_on_skip boolean NOT NULL DEFAULT false: the same flag copied into the order's snapshot at
--    materialization. Part of the snapshot, so it joins the immutable column list: tg_immutable_keys is dropped and re-created with the FULL
--    M128 list (32 columns counted on disk, the spec P13 says 33; M128 is the newest re-creation on disk, no later migration touches
--    this trigger, re-read at build) plus notify_on_skip, 33 in all. Every earlier column stays immutable; only notify_on_skip is added.
--    tg_work_order_child_sealed,
--    tg_work_order_step_guard, tg_bump_row_version, tg_reject_delete and tg_reject_truncate are unchanged.
-- No CHECK: the flag is meaningful on any step type (the skip is the act, not the type); whether a skip is allowed at all stays the
-- service's rule (required, and skippable from the pack step). RLS (ENABLE and FORCE, ww_tenant_isolation) and the table privileges
-- (select, insert and update only, no DELETE) of both tables are unchanged.
-- Re-runnable: ADD COLUMN IF NOT EXISTS; the trigger is dropped IF EXISTS before it is created.
-- Locks: ADD COLUMN with a constant default is catalog only (no rewrite); the trigger swap takes a short ACCESS EXCLUSIVE lock on
-- app.work_order_step (no scan).

-- ---------------------------------------------------------------- 1. checklist_template_step.notify_on_skip
ALTER TABLE app.checklist_template_step ADD COLUMN IF NOT EXISTS notify_on_skip boolean NOT NULL DEFAULT false;

-- ---------------------------------------------------------------- 2. work_order_step.notify_on_skip (snapshot, immutable)
ALTER TABLE app.work_order_step ADD COLUMN IF NOT EXISTS notify_on_skip boolean NOT NULL DEFAULT false;
DROP TRIGGER IF EXISTS tg_immutable_keys ON app.work_order_step;
CREATE TRIGGER tg_immutable_keys BEFORE UPDATE ON app.work_order_step FOR EACH ROW EXECUTE FUNCTION platform.tg_immutable_keys(
  'work_order_id', 'work_order_asset_id', 'sequence', 'source_template_id', 'source_version_id', 'source_step_id', 'step_type', 'label',
  'help_text', 'required', 'before_start', 'block_mode', 'unit_id', 'min_value', 'max_value', 'meter_id', 'max_length', 'min_count',
  'allow_before_after', 'meaning_id', 'signer_role_id', 'choices', 'on_fail', 'notify_role_ids', 'notify_user_ids', 'follow_up_type_id',
  'offer_out_of_service', 'created_at', 'created_by', 'limit_key', 'on_out_of_range', 'pack_step_code', 'notify_on_skip');
