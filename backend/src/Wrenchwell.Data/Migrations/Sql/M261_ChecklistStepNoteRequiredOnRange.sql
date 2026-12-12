-- M261 (Run 13b round R3, a note required on an out-of-range reading; HCF-44, SA-10). Additive only: M001-M130 and M200-M260 are not
-- edited. No new table, no data change: every existing step gets note_required_on_range false (the built behaviour: an out-of-range
-- reading with no note is accepted).
-- app.checklist_template_step gains note_required_on_range boolean NOT NULL DEFAULT false: a number reading outside the licensee's limit
-- (limit_key, M100) or the step's own min and max needs a note before it is stored.
-- ck_checklist_template_step_note_required: the flag belongs to a number step, as limit_key and on_out_of_range do
-- (ck_checklist_template_step_limit, M100).
-- Triggers stay as M037 left them: tg_checklist_version_child_frozen (WW001) refuses any insert or update of a step whose version is
-- not a draft, whole row, so the new column is frozen with a published version exactly as limit_key and on_out_of_range are;
-- tg_immutable_keys lists version_id, created_at and created_by only (not limit_key or on_out_of_range), so the new column is not added
-- to it. RLS (ENABLE and FORCE, ww_tenant_isolation) and the table privileges (select, insert and update only) are unchanged.
-- Re-runnable: ADD COLUMN IF NOT EXISTS, and the CHECK is dropped IF EXISTS before it is added.
-- Locks: ADD COLUMN with a constant default is catalog only (no rewrite); the CHECK is added NOT VALID (a short ACCESS EXCLUSIVE lock, no
-- scan) and validated after (a scan without rewrite under SHARE UPDATE EXCLUSIVE).

ALTER TABLE app.checklist_template_step ADD COLUMN IF NOT EXISTS note_required_on_range boolean NOT NULL DEFAULT false;
ALTER TABLE app.checklist_template_step DROP CONSTRAINT IF EXISTS ck_checklist_template_step_note_required;
ALTER TABLE app.checklist_template_step ADD CONSTRAINT ck_checklist_template_step_note_required CHECK (step_type = 'number' OR NOT note_required_on_range) NOT VALID;
ALTER TABLE app.checklist_template_step VALIDATE CONSTRAINT ck_checklist_template_step_note_required;
